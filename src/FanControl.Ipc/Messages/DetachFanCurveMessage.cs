using System.Text;

namespace FanControl.Ipc;

public sealed record DetachFanCurveMessage(string FanId) : IMessage
{
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.DetachFanCurve;

    public Task<IMessage> ReadPayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var fanId = reader.ReadString();
        return Task.FromResult<IMessage>(new DetachFanCurveMessage(fanId));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(FanId);
        writer.Flush();
        return Task.CompletedTask;
    }
}
