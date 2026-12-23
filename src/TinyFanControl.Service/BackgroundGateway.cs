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

    /// <summary>One worker for the persistent UI app and one for CLI/diagnostics; any other waits for one of the two.</summary>
    internal int MaxConcurrentClients { get; init; } = 2;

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
            // The others open their instance once the first has made sure that no other process holds the name.
            var first = await OpenPipeAsync(firstInstanceOnly: true, stoppingToken).ConfigureAwait(false);
            var workers = new Task[MaxConcurrentClients];
            for (var i = 0; i < workers.Length; i++)
            {
                workers[i] = ServeClientsAsync(i == 0 ? first : null, stoppingToken);
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        Logger.LogInformation("IPC host stopped.");
    }

    /// <summary>Serves one client after another, over each pipe for as long as it can take the next.</summary>
    /// <param name="first">The pipe to start with, if it is open already.</param>
    private async Task ServeClientsAsync(NamedPipeServerStream? first, CancellationToken stoppingToken)
    {
        while (true)
        {
            await using var pipe = first ?? await OpenPipeAsync(firstInstanceOnly: false, stoppingToken).ConfigureAwait(false);
            first = null;
            while (await ServeClientAsync(pipe, stoppingToken).ConfigureAwait(false))
            {
            }
        }
    }

    /// <summary>
    /// Waits for a client and serves it until it leaves or goes quiet. Returns whether the pipe can take the next: not while
    /// the client may still have to read its last answer, which disconnecting the pipe, unlike closing it, throws away.
    /// </summary>
    private async Task<bool> ServeClientAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        var connected = false;
        try
        {
            await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
            connected = true;
            await Protocol.ServeSessionAsync(
                pipe,
                request => request is RequestDiagnosticsMessage ? DiagnoseAsync(stoppingToken) : HandleAsync(request, stoppingToken),
                ClientPatience,
                IdlePatience,
                stoppingToken).ConfigureAwait(false);
            if (!stoppingToken.IsCancellationRequested)
            {
                pipe.Disconnect();
                return true;
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            Logger.LogWarning("Hung up on a client that took longer than {Patience}.", ClientPatience);
        }
        catch (ProtocolMismatchException exception)
        {
            Logger.LogWarning("A client on another protocol version connected: {Reason}", exception.Message);
        }
        catch (IOException) when (connected)
        {
            // The client is gone, e.g. because its process ended.
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogError(exception, connected ? "IPC request handling failed." : "Waiting for IPC connection failed.");
        }

        return false;
    }

    private async Task<NamedPipeServerStream> OpenPipeAsync(bool firstInstanceOnly, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return ServicePipe.Listen(ListeningPipeName, MaxConcurrentClients, firstInstanceOnly);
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
