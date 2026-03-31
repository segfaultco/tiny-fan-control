using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;

namespace FanControl.WinUI3.Services;

public sealed class MessageDispatcher
{
    private const string PipeName = "fancontrol-service";

    private StreamProtocol Protocol { get; } = new();

    public Task<CurrentSnapshotMessage> RequestSnapshotAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync(new RequestSnapshotMessage(), cancellationToken);
    }

    public Task<CurrentSnapshotMessage> AttachFanCurveAsync(
        string fanId,
        string sensorId,
        IReadOnlyList<AttachFanCurveMessage.CurvePointDto> points,
        float temperatureHysteresisC,
        int probeIntervalMs,
        CancellationToken cancellationToken = default)
    {
        return SendAsync(
            new AttachFanCurveMessage(fanId, sensorId, points, temperatureHysteresisC, probeIntervalMs),
            cancellationToken);
    }

    public Task<CurrentSnapshotMessage> DetachFanCurveAsync(string fanId, CancellationToken cancellationToken = default)
    {
        return SendAsync(new DetachFanCurveMessage(fanId), cancellationToken);
    }

    private async Task<CurrentSnapshotMessage> SendAsync(IMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        await using var pipe = new NamedPipeClientStream(
            ".",
            PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);

        await Protocol.WriteAsync(pipe, message).ConfigureAwait(false);
        await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);

        var response = await Protocol.ReadAsync(pipe).ConfigureAwait(false);

        return response as CurrentSnapshotMessage
            ?? throw new InvalidDataException($"Unexpected IPC response type: {response.Identifier}.");
    }
}
