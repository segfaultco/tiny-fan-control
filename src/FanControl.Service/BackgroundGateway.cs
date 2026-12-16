using System.Collections.Concurrent;
using System.IO.Pipes;
using FanControl.App;
using FanControl.Ipc;
using FanControl.Service.Updates;

namespace FanControl.Service;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class BackgroundGateway(
   IFanControlApp app,
   ClientActivity clientActivity,
   IConfiguration configuration,
   ILogger<BackgroundGateway> logger,
   UpdateWorker? updates = null) : BackgroundService
{
    private static readonly TimeSpan ListenRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a client may take to finish its handshake/first request, or to accept an answer.
    /// </summary>
    private static readonly TimeSpan ClientPatience = TimeSpan.FromSeconds(1);

    /// <summary>How long a persistent client connection stays open waiting for its next poll.</summary>
    private static readonly TimeSpan IdlePatience = TimeSpan.FromSeconds(15);

    /// <summary>Allows the persistent UI app and one-off CLI/diagnostics clients to talk without blocking each other.</summary>
    private const int MaxConcurrentClients = 4;

    /// <summary>The name this gateway listens on; tests use their own, apart from a running service's.</summary>
    internal string ListeningPipeName { get; init; } = ServicePipe.Name;

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundGateway> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));
    private IConfiguration Configuration { get; } = configuration ?? throw new ArgumentNullException(nameof(configuration));
    private StreamProtocol Protocol { get; } = new();

    /// <summary>The updater, which most builds don't have; see <see cref="UpdateServices"/>.</summary>
    private UpdateWorker? Updates { get; } = updates;

    private readonly SemaphoreSlim _slots = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly ConcurrentStack<NamedPipeServerStream> _reusablePipes = new();
    private readonly ConcurrentDictionary<Task, byte> _activeSessions = new();
    private int _openPipes;

    /// <summary>
    /// Only SYSTEM and Administrators have CreateNewInstance on the pipe's ACL (see <see cref="ServicePipe"/>).
    /// When running as the installed service (or elevated), keep concurrent persistent sessions so the app never
    /// reconnects on every poll. When unelevated (dev/tests), serve one request per pipe instance.
    /// </summary>
    private static readonly bool SupportsConcurrentSessions = Environment.IsPrivilegedProcess;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("IPC host listening on pipe {PipeName}.", ListeningPipeName);

        if (!SupportsConcurrentSessions)
        {
            await RunSingleInstanceLoopAsync(stoppingToken).ConfigureAwait(false);
            Logger.LogInformation("IPC host stopped.");
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _slots.WaitAsync(stoppingToken).ConfigureAwait(false);
                NamedPipeServerStream pipe;
                try
                {
                    pipe = await AcquirePipeAsync(stoppingToken).ConfigureAwait(false);
                }
                catch
                {
                    _slots.Release();
                    throw;
                }

                try
                {
                    await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    DisposePipe(pipe);
                    _slots.Release();
                    break;
                }
                catch (Exception exception)
                {
                    Logger.LogError(exception, "Waiting for IPC connection failed.");
                    DisposePipe(pipe);
                    _slots.Release();
                    continue;
                }

                var session = ServeClientAsync(pipe, stoppingToken);
                _activeSessions[session] = 0;
                _ = session.ContinueWith(static (task, state) => ((ConcurrentDictionary<Task, byte>)state!).TryRemove(task, out _), _activeSessions, TaskContinuationOptions.ExecuteSynchronously);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await Task.WhenAll(_activeSessions.Keys).ConfigureAwait(false);
            while (_reusablePipes.TryPop(out var idle))
            {
                DisposePipe(idle);
            }

            Logger.LogInformation("IPC host stopped.");
        }
    }

    private async Task RunSingleInstanceLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = await ListenSingleAsync(stoppingToken).ConfigureAwait(false);
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);

                using var patience = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                patience.CancelAfter(ClientPatience);
                await Protocol.ServeAsync(pipe, async request =>
                {
                    patience.CancelAfter(Timeout.InfiniteTimeSpan);
                    var answer = await (request is RequestDiagnosticsMessage ? DiagnoseAsync(stoppingToken) : HandleAsync(request, stoppingToken)).ConfigureAwait(false);
                    patience.CancelAfter(ClientPatience);
                    return answer;
                }, patience.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                Logger.LogWarning("Hung up on a client that took longer than {Patience}.", ClientPatience);
            }
            catch (ProtocolMismatchException exception)
            {
                Logger.LogWarning("A client on another protocol version connected: {Reason}", exception.Message);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "IPC request handling failed.");
            }
        }
    }

    private async Task<NamedPipeServerStream> ListenSingleAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return ServicePipe.Listen(ListeningPipeName);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Creating pipe {PipeName} failed; trying again in {Delay}.", ListeningPipeName, ListenRetryDelay);
            }

            await Task.Delay(ListenRetryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ServeClientAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        var reusable = false;
        try
        {
            await Protocol.ServeSessionAsync(
                pipe,
                request => request is RequestDiagnosticsMessage ? DiagnoseAsync(stoppingToken) : HandleAsync(request, stoppingToken),
                ClientPatience,
                IdlePatience,
                stoppingToken).ConfigureAwait(false);

            if (!stoppingToken.IsCancellationRequested && pipe.IsConnected)
            {
                pipe.Disconnect();
            }

            reusable = !stoppingToken.IsCancellationRequested && _reusablePipes.Count < 2;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("Hung up on a client that took longer than {Patience}.", ClientPatience);
        }
        catch (ProtocolMismatchException exception)
        {
            Logger.LogWarning("A client on another protocol version connected: {Reason}", exception.Message);
        }
        catch (IOException)
        {
            // Client disconnected abruptly (e.g. process exit).
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "IPC request handling failed.");
        }
        finally
        {
            if (reusable)
            {
                _reusablePipes.Push(pipe);
            }
            else
            {
                DisposePipe(pipe);
            }

            _slots.Release();
        }
    }

    /// <summary>Reuses a disconnected pipe if available, else opens a new one (requiring FirstPipeInstance for the first).</summary>
    private async Task<NamedPipeServerStream> AcquirePipeAsync(CancellationToken cancellationToken)
    {
        if (_reusablePipes.TryPop(out var cached))
        {
            return cached;
        }

        while (true)
        {
            var first = Volatile.Read(ref _openPipes) == 0;
            try
            {
                var pipe = ServicePipe.Listen(ListeningPipeName, MaxConcurrentClients, firstInstanceOnly: first);
                Interlocked.Increment(ref _openPipes);
                return pipe;
            }
            catch when (!first && Volatile.Read(ref _openPipes) == 0)
            {
                // The last open pipe closed right before we joined it; retry immediately as the first instance.
                continue;
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Creating pipe {PipeName} failed; trying again in {Delay}.", ListeningPipeName, ListenRetryDelay);
            }

            await Task.Delay(ListenRetryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    private void DisposePipe(NamedPipeServerStream pipe)
    {
        pipe.Dispose();
        Interlocked.Decrement(ref _openPipes);
    }

    /// <summary>Does what a client asks. The answer is how things are after it, or why it failed.</summary>
    private async Task<IMessage> HandleAsync(IMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await (message switch
            {
                RequestSnapshotMessage => StartWatchingAsync(cancellationToken),
                SaveFanCurveMessage save => App.SaveFanCurveAsync(DefinitionOf(save), cancellationToken),
                DeleteFanCurveMessage delete => App.DeleteFanCurveAsync(ParseCurveId(delete.CurveId), cancellationToken),
                SetFanModeMessage set => App.SetFanModeAsync(set.FanId, (FanMode)set.Mode, cancellationToken),
                SetThermalProfileMessage set => App.SetThermalProfileAsync(set.ProfileId, cancellationToken),
                IdentifyFanMessage identify => App.IdentifyFanAsync(identify.FanId, cancellationToken),
                CheckForUpdatesMessage or InstallUpdateMessage or SetUpdateChecksMessage => UpdateAsync(message),
                StartDiscoveryMessage => App.StartDiscoveryAsync(cancellationToken),
                TestDiscoveryCandidateMessage test => App.TestDiscoveryCandidateAsync(test.Candidate, cancellationToken),
                AcceptDiscoveryCandidateMessage accept => App.AcceptDiscoveryCandidateAsync(accept.Candidate, cancellationToken),
                CancelDiscoveryMessage => App.CancelDiscoveryAsync(cancellationToken),
                _ => throw new InvalidDataException($"Unsupported IPC message type: {message.Identifier}."),
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "A client's {Request} request failed.", message.Identifier);
            return new RequestFailedMessage(ReasonOf(exception));
        }

        if (message is not RequestSnapshotMessage)
            Logger.LogDebug("Done for a client: {Request}", message);

        return Snapshots.Of(App, Updates?.Status);
    }

    private Task UpdateAsync(IMessage request)
    {
        if (Updates is null)
            throw new InvalidOperationException("This version of Fan Control doesn't update itself.");

        Updates.Handle(request);
        return Task.CompletedTask;
    }

    private async Task<IMessage> DiagnoseAsync(CancellationToken cancellationToken) =>
        new DiagnosticsMessage(await ServiceReport.WriteAsync(App, Configuration, cancellationToken).ConfigureAwait(false));

    /// <summary>With nobody watching, the daemon reads only what the curves need; whoever looks first gets the rest read now.</summary>
    private async Task StartWatchingAsync(CancellationToken cancellationToken)
    {
        if (!ClientActivity.IsWatched)
        {
            try
            {
                await App.RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (FanCurvesFailedException)
            {
                // The readings are in, and the daemon's next tick reports the curve.
            }
        }

        ClientActivity.RecordRequest();
    }

    /// <summary>The exception's message, without the parameter name that .NET adds to an argument's.</summary>
    private static string ReasonOf(Exception exception) =>
        exception is ArgumentException { ParamName: { } parameter }
            ? exception.Message.Replace($" (Parameter '{parameter}')", string.Empty)
            : exception.Message;

    private static FanCurveDefinition DefinitionOf(SaveFanCurveMessage message) => new(
        ParseCurveId(message.CurveId),
        message.Name,
        message.SensorId,
        message.FanIds,
        message.Points.Select(point => (point.TemperatureC, point.Percentage)).ToArray(),
        message.TemperatureHysteresisC,
        message.ProbeIntervalMs);

    private static Guid ParseCurveId(string curveId) =>
        Guid.TryParse(curveId, out var parsed) ? parsed : throw new InvalidDataException($"'{curveId}' is not a valid curve id.");
}
