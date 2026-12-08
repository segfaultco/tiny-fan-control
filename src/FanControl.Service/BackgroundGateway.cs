using System.IO.Pipes;
using FanControl.App;
using FanControl.Ipc;

namespace FanControl.Service;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class BackgroundGateway(
   IFanControlApp app,
   ClientActivity clientActivity,
   ILogger<BackgroundGateway> logger) : BackgroundService
{
    private static readonly TimeSpan ListenRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a client may take to send its request, and again to take the answer. Clients are served one at a time, so
    /// this is how long a stuck one holds up the next; the app waits 2 seconds for a snapshot.
    /// </summary>
    private static readonly TimeSpan ClientPatience = TimeSpan.FromSeconds(1);

    /// <summary>The name this gateway listens on; tests use their own, apart from a running service's.</summary>
    internal string ListeningPipeName { get; init; } = ServicePipe.Name;

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundGateway> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));
    private StreamProtocol Protocol { get; } = new();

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
            ClientActivity.RecordRequest();
            var answer = await HandleAsync(request, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Does what a client asks; the answer is always how things are after it.</summary>
    private async Task<IMessage> HandleAsync(IMessage message, CancellationToken cancellationToken)
    {
        await (message switch
        {
            RequestSnapshotMessage => Task.CompletedTask,
            SaveFanCurveMessage save => App.SaveFanCurveAsync(DefinitionOf(save), cancellationToken),
            DeleteFanCurveMessage delete => App.DeleteFanCurveAsync(ParseCurveId(delete.CurveId), cancellationToken),
            SetFanModeMessage set => App.SetFanModeAsync(set.FanId, (FanMode)set.Mode, cancellationToken),
            SetThermalProfileMessage set => App.SetThermalProfileAsync(set.ProfileId, cancellationToken),
            IdentifyFanMessage identify => App.IdentifyFanAsync(identify.FanId, cancellationToken),
            _ => throw new InvalidDataException($"Unsupported IPC message type: {message.Identifier}."),
        }).ConfigureAwait(false);

        return Snapshots.Of(App);
    }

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
