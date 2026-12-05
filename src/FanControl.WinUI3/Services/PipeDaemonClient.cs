using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>Talks to FanControl.Service over its named pipe, one connection per request.</summary>
public sealed class PipeDaemonClient : IDaemonClient
{
    private const string PipeName = "fancontrol-service";

    private readonly StreamProtocol _protocol = new();

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) =>
        SendAsync(new RequestSnapshotMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> AttachCurveAsync(string fanId, FanCurve curve, CancellationToken cancellationToken)
    {
        var points = curve.Points
            .Select(point => new AttachFanCurveMessage.CurvePointDto((float)point.TemperatureC, point.Percentage))
            .ToArray();

        return SendAsync(
            new AttachFanCurveMessage(fanId, curve.SensorId, points, curve.HysteresisC, curve.ProbeIntervalMs),
            cancellationToken);
    }

    public Task<CurrentSnapshotMessage> DetachCurveAsync(string fanId, CancellationToken cancellationToken) =>
        SendAsync(new DetachFanCurveMessage(fanId), cancellationToken);

    private async Task<CurrentSnapshotMessage> SendAsync(IMessage message, CancellationToken cancellationToken)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

        await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
        await _protocol.WriteAsync(pipe, message).WaitAsync(cancellationToken).ConfigureAwait(false);
        await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);

        // The protocol has no cancellation of its own; don't let a stalled service hang the caller.
        var response = await _protocol.ReadAsync(pipe).WaitAsync(cancellationToken).ConfigureAwait(false);

        return response as CurrentSnapshotMessage
            ?? throw new InvalidDataException($"Unexpected IPC response type: {response.Identifier}.");
    }
}
