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
    public const string PipeName = "fancontrol-service";

    private IFanControlApp App { get; } = app ?? throw new ArgumentNullException(nameof(app));
    private ILogger<BackgroundGateway> Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    private ClientActivity ClientActivity { get; } = clientActivity ?? throw new ArgumentNullException(nameof(clientActivity));
    private StreamProtocol Protocol { get; } = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Logger.LogInformation("IPC host listening on pipe {PipeName}.", PipeName);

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
            catch (Exception exception)
            {
                Logger.LogError(exception, "IPC request handling failed.");
            }
        }

        Logger.LogInformation("IPC host stopped.");
    }

    private async Task HandleNextConnectionAsync(CancellationToken cancellationToken)
    {
        await using var pipe = CreatePipeServer();

        await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        var request = await Protocol.ReadAsync(pipe).ConfigureAwait(false);
        ClientActivity.RecordRequest();
        var response = await HandleAsync(request, cancellationToken).ConfigureAwait(false);
        await Protocol.WriteAsync(pipe, response).ConfigureAwait(false);
        await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static NamedPipeServerStream CreatePipeServer()
    {
        return NamedPipeServerStreamAcl.Create(
            PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            CreatePipeSecurity());
    }

    private static PipeSecurity CreatePipeSecurity()
    {
        var security = new PipeSecurity();
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var localSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var builtInAdministrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        security.AddAccessRule(new PipeAccessRule(authenticatedUsers, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(localSystem, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(builtInAdministrators, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private async Task<IMessage> HandleAsync(IMessage message, CancellationToken cancellationToken)
    {
        return message switch
        {
            RequestSnapshotMessage => await GetSnapshotAsync(cancellationToken).ConfigureAwait(false),
            AttachFanCurveMessage attachFanCurveMessage => await AttachFanCurveAsync(attachFanCurveMessage, cancellationToken).ConfigureAwait(false),
            DetachFanCurveMessage detachFanCurveMessage => await DetachFanCurveAsync(detachFanCurveMessage, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidDataException($"Unsupported IPC message type: {message.Identifier}.")
        };
    }

    private async Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        return CreateSnapshot();
    }

    private async Task<CurrentSnapshotMessage> AttachFanCurveAsync(AttachFanCurveMessage message, CancellationToken cancellationToken)
    {
        await App.AttachFanCurveAsync(
            message.FanId,
            message.SensorId,
            message.Points.Select(point => (point.TemperatureC, point.Percentage)),
            message.TemperatureHysteresisC,
            message.ProbeIntervalMs,
            cancellationToken).ConfigureAwait(false);

        return CreateSnapshot();
    }

    private async Task<CurrentSnapshotMessage> DetachFanCurveAsync(DetachFanCurveMessage message, CancellationToken cancellationToken)
    {
        await App.DetachFanCurveAsync(message.FanId, cancellationToken).ConfigureAwait(false);
        return CreateSnapshot();
    }

    private CurrentSnapshotMessage CreateSnapshot()
    {
        var sensors = App.TemperatureSensors
            .Select(sensor => new CurrentSnapshotMessage.TemperatureSensorDto(
                sensor.Id,
                sensor.Name,
                sensor.CurrentTemperature,
                sensor.ProbeIntervalMs))
            .ToArray();

        var fanCurves = App.FanCurves
            .Select(curve => new CurrentSnapshotMessage.FanCurveDto(
                curve.Id.ToString(),
                curve.Fan.Id,
                curve.Sensor.Id,
                curve.TemperatureHysteresisC,
                curve.ProbeIntervalMs,
                curve.LastAppliedPercentage,
                curve.Points
                    .Select(point => new CurrentSnapshotMessage.CurvePointDto(point.TemperatureC, point.Percentage))
                    .ToArray()))
            .ToArray();

        var fans = App.Fans
            .Select(fan => new CurrentSnapshotMessage.FanDeviceDto(
                fan.Id,
                fan.Name,
                fan.MinimumSpeed,
                fan.MaximumSpeed,
                fan.IsControllable,
                fan.CurrentSpeed))
            .ToArray();

        return new CurrentSnapshotMessage(sensors, fanCurves, fans);
    }
}
