using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FanControl.App.Abstractions;
using FanControl.Ipc;

namespace FanControl.Service;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class BackgroundGateway(
   IFanControlApp app,
   ClientActivity clientActivity,
   ILogger<BackgroundGateway> logger) : BackgroundService
{
    /// <summary>
    /// Holds what one side writes until the other reads it, a whole snapshot included. Without it a write waits for its
    /// reader, and a connection deadlocks: the client is still writing its request while the service writes its hello.
    /// </summary>
    private const int BufferSize = 64 * 1024;

    private static readonly TimeSpan CreateRetryDelay = TimeSpan.FromSeconds(2);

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
        await using var pipe = await CreatePipeServerAsync(cancellationToken).ConfigureAwait(false);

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
    private async Task<NamedPipeServerStream> CreatePipeServerAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return CreatePipeServer();
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Creating pipe {PipeName} failed; trying again in {Delay}.", ListeningPipeName, CreateRetryDelay);
            }

            await Task.Delay(CreateRetryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    private NamedPipeServerStream CreatePipeServer()
    {
        return NamedPipeServerStreamAcl.Create(
            ListeningPipeName,
            PipeDirection.InOut,
            1, // only this one: .NET then refuses to join a pipe that another process created
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            BufferSize,
            BufferSize,
            CreatePipeSecurity());
    }

    private static PipeSecurity CreatePipeSecurity()
    {
        var security = new PipeSecurity();
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var localSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var builtInAdministrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);

        security.AddAccessRule(new PipeAccessRule(network, PipeAccessRights.FullControl, AccessControlType.Deny)); // pipes are reachable from other machines
        security.AddAccessRule(new PipeAccessRule(authenticatedUsers, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(localSystem, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(builtInAdministrators, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private async Task<IMessage> HandleAsync(IMessage message, CancellationToken cancellationToken)
    {
        return message switch
        {
            RequestSnapshotMessage => Snapshots.Of(App),
            SaveFanCurveMessage saveFanCurveMessage => await SaveFanCurveAsync(saveFanCurveMessage, cancellationToken).ConfigureAwait(false),
            DeleteFanCurveMessage deleteFanCurveMessage => await DeleteFanCurveAsync(deleteFanCurveMessage, cancellationToken).ConfigureAwait(false),
            SetFanModeMessage setFanModeMessage => await SetFanModeAsync(setFanModeMessage, cancellationToken).ConfigureAwait(false),
            SetThermalProfileMessage setThermalProfileMessage => await SetThermalProfileAsync(setThermalProfileMessage, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidDataException($"Unsupported IPC message type: {message.Identifier}.")
        };
    }

    private async Task<CurrentSnapshotMessage> SaveFanCurveAsync(SaveFanCurveMessage message, CancellationToken cancellationToken)
    {
        await App.SaveFanCurveAsync(
            new FanCurveDefinition(
                ParseCurveId(message.CurveId),
                message.Name,
                message.SensorId,
                message.FanIds,
                message.Points.Select(point => (point.TemperatureC, point.Percentage)).ToArray(),
                message.TemperatureHysteresisC,
                message.ProbeIntervalMs),
            cancellationToken).ConfigureAwait(false);

        return Snapshots.Of(App);
    }

    private async Task<CurrentSnapshotMessage> DeleteFanCurveAsync(DeleteFanCurveMessage message, CancellationToken cancellationToken)
    {
        await App.DeleteFanCurveAsync(ParseCurveId(message.CurveId), cancellationToken).ConfigureAwait(false);
        return Snapshots.Of(App);
    }

    private async Task<CurrentSnapshotMessage> SetFanModeAsync(SetFanModeMessage message, CancellationToken cancellationToken)
    {
        await App.SetFanModeAsync(message.FanId, (FanMode)message.Mode, cancellationToken).ConfigureAwait(false);
        return Snapshots.Of(App);
    }

    private async Task<CurrentSnapshotMessage> SetThermalProfileAsync(SetThermalProfileMessage message, CancellationToken cancellationToken)
    {
        await App.SetThermalProfileAsync(message.ProfileId, cancellationToken).ConfigureAwait(false);
        return Snapshots.Of(App);
    }

    private static Guid ParseCurveId(string curveId) =>
        Guid.TryParse(curveId, out var parsed) ? parsed : throw new InvalidDataException($"'{curveId}' is not a valid curve id.");
}
