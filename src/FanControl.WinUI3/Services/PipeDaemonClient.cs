using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>Talks to FanControl.Service over its named pipe, one connection per request.</summary>
public sealed class PipeDaemonClient : IDaemonClient
{
    private readonly StreamProtocol _protocol = new();

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) =>
        SendAsync(new RequestSnapshotMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> SaveCurveAsync(string curveId, FanCurve curve, CancellationToken cancellationToken)
    {
        var points = curve.Points.Select(point => point.ToDto()).ToArray();

        return SendAsync(
            new SaveFanCurveMessage(curveId, curve.Name, curve.SensorId, curve.FanIds, points, curve.HysteresisC, curve.ProbeIntervalMs),
            cancellationToken);
    }

    public Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken) =>
        SendAsync(new DeleteFanCurveMessage(curveId), cancellationToken);

    public Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken) =>
        SendAsync(new SetFanModeMessage(fanId, mode), cancellationToken);

    public Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken) =>
        SendAsync(new SetThermalProfileMessage(profileId), cancellationToken);

    public Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken) =>
        SendAsync(new IdentifyFanMessage(fanId), cancellationToken);

    private async Task<CurrentSnapshotMessage> SendAsync(IMessage message, CancellationToken cancellationToken)
    {
        await using var pipe = await ServicePipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
        var response = await _protocol.RequestAsync(pipe, message, cancellationToken).ConfigureAwait(false);

        return response as CurrentSnapshotMessage
            ?? throw new InvalidDataException($"Unexpected IPC response type: {response.Identifier}.");
    }
}
