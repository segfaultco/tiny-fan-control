using System.IO.Pipes;
using TinyFanControl.App;
using TinyFanControl.Ipc;
using TinyFanControl.Service.Updates;

namespace TinyFanControl.Service;

public sealed class BackgroundGateway(
   ITinyFanControlApp app,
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

    /// <summary>What Windows answers when a client connected and left before the gateway got to it: ERROR_NO_DATA.</summary>
    private const int PipeClosing = unchecked((int)0x800700E8);

    /// <summary>
    /// How many clients may be connected at once: the app, and each command line that keeps showing something. It only bounds what
    /// a program that never hangs up can take; a client beyond it waits until another leaves.
    /// </summary>
    internal int MaxConcurrentClients { get; init; } = 16;

    /// <summary>The name this gateway listens on; tests use their own, apart from a running service's.</summary>
    internal string ListeningPipeName { get; init; } = ServicePipe.Name;

    private ITinyFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundGateway> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));
    private IConfiguration Configuration { get; } = configuration ?? throw new ArgumentNullException(nameof(configuration));
    private StreamProtocol Protocol { get; } = new();

    /// <summary>The updater, which most builds don't have; see <see cref="UpdateServices"/>.</summary>
    private UpdateWorker? Updates { get; } = updates;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("IPC host listening on pipe {PipeName}.", ListeningPipeName);
        try
        {
            await AcceptClientsAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        Logger.LogInformation("IPC host stopped.");
    }

    /// <summary>
    /// Serves each client over a pipe of its own, while one more waits for the next client. A client may stay connected for as
    /// long as it runs, so none may have to wait for another to leave. An idle service has only the one pipe open.
    /// </summary>
    private async Task AcceptClientsAsync(CancellationToken stoppingToken)
    {
        var clients = new List<Task>();
        NamedPipeServerStream? waiting = await OpenPipeAsync(firstInstanceOnly: true, stoppingToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var connected = await WaitForClientAsync(waiting, stoppingToken).ConfigureAwait(false);

                // Tried once while this one still holds the name, so that no other process can take it.
                var next = OpenPipeAsync(firstInstanceOnly: false, stoppingToken);
                clients.RemoveAll(client => client.IsCompleted);
                if (connected)
                {
                    clients.Add(ServeClientAsync(waiting, stoppingToken));
                    waiting = null; // closed there, not below while it is still served
                }
                else
                {
                    await waiting.DisposeAsync().ConfigureAwait(false);
                }

                waiting = await next.ConfigureAwait(false);
                if (clients.Count == MaxConcurrentClients)
                {
                    await Task.WhenAny(clients).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (waiting is not null)
            {
                await waiting.DisposeAsync().ConfigureAwait(false);
            }

            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private async Task<bool> WaitForClientAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        try
        {
            await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (exception.HResult != PipeClosing)
                Logger.LogError(exception, "Waiting for IPC connection failed.");

            return false;
        }
    }

    /// <summary>
    /// Serves a client until it leaves or goes quiet, then closes its pipe. Not disconnects it, which would throw away an
    /// answer that the client still has to read.
    /// </summary>
    private async Task ServeClientAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        await using var closing = pipe;

        // Leaves the loop that accepts clients: a slow answer must not hold up the next one.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            await Protocol.ServeSessionAsync(
                pipe,
                request => request is RequestDiagnosticsMessage ? DiagnoseAsync(stoppingToken) : HandleAsync(request, stoppingToken),
                ClientPatience,
                IdlePatience,
                stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            Logger.LogWarning("Hung up on a client that took longer than {Patience}.", ClientPatience);
        }
        catch (ProtocolMismatchException exception)
        {
            Logger.LogWarning("A client on another protocol version connected: {Reason}", exception.Message);
        }
        catch (IOException)
        {
            // The client is gone, e.g. because its process ended.
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, "IPC request handling failed.");
        }
    }

    private async Task<NamedPipeServerStream> OpenPipeAsync(bool firstInstanceOnly, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // One more, which waits for the next client.
                return ServicePipe.Listen(ListeningPipeName, MaxConcurrentClients + 1, firstInstanceOnly);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Creating pipe {PipeName} failed; trying again in {Delay}.", ListeningPipeName, ListenRetryDelay);
            }

            await Task.Delay(ListenRetryDelay, cancellationToken).ConfigureAwait(false);
        }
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
                StartHeaderCheckMessage => App.StartHeaderCheckAsync(cancellationToken),
                CancelHeaderCheckMessage => App.CancelHeaderCheckAsync(cancellationToken),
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
            throw new InvalidOperationException("This version of TinyFanControl doesn't update itself.");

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
