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
    /// How long a client may take to send its request, and again to take the answer. Clients are served one at a time, so
    /// this is how long a stuck one holds up the next, which waits 2 seconds for its turn.
    /// </summary>
    private static readonly TimeSpan ClientPatience = TimeSpan.FromSeconds(1);

    /// <summary>The name this gateway listens on; tests use their own, apart from a running service's.</summary>
    internal string ListeningPipeName { get; init; } = ServicePipe.Name;

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundGateway> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));
    private IConfiguration Configuration { get; } = configuration ?? throw new ArgumentNullException(nameof(configuration));
    private StreamProtocol Protocol { get; } = new();

    /// <summary>The updater, which most builds don't have; see <see cref="UpdateServices"/>.</summary>
    private UpdateWorker? Updates { get; } = updates;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("IPC host listening on pipe {PipeName}.", ListeningPipeName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await HandleNextConnectionAsync(stoppingToken).ConfigureAwait(false);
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

        Logger.LogInformation("IPC host stopped.");
    }

    private async Task HandleNextConnectionAsync(CancellationToken cancellationToken)
    {
        await using var pipe = await ListenAsync(cancellationToken).ConfigureAwait(false);

        await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(ClientPatience);
        await Protocol.ServeAsync(pipe, async request =>
        {
            patience.CancelAfter(Timeout.InfiniteTimeSpan); // the client waits for the service now
            var answer = await (request is RequestDiagnosticsMessage ? DiagnoseAsync(cancellationToken) : HandleAsync(request, cancellationToken)).ConfigureAwait(false);
            patience.CancelAfter(ClientPatience);
            return answer;
        }, patience.Token).ConfigureAwait(false);
    }

    /// <summary>Keeps trying while it fails, as when another process holds the name: the daemon cools the machine with or without clients.</summary>
    private async Task<NamedPipeServerStream> ListenAsync(CancellationToken cancellationToken)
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
