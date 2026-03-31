using System.Text;

namespace FanControl.Ipc;

public sealed class StreamProtocol
{
    public Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var identifier = (IMessage.IpcMessageType)reader.ReadByte();

        return identifier switch
        {
            IMessage.IpcMessageType.CurrentSnapshot => new CurrentSnapshotMessage([], [], []).ReadPayloadAsync(stream),
            IMessage.IpcMessageType.RequestSnapshot => new RequestSnapshotMessage().ReadPayloadAsync(stream),
            IMessage.IpcMessageType.AttachFanCurve => new AttachFanCurveMessage(string.Empty, string.Empty, [], 0, 0).ReadPayloadAsync(stream),
            IMessage.IpcMessageType.DetachFanCurve => new DetachFanCurveMessage(string.Empty).ReadPayloadAsync(stream),
            _ => throw new InvalidDataException($"Unknown message type: {identifier}."),
        };
    }

    public async Task WriteAsync(Stream stream, IMessage message)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write((byte)message.Identifier);
        writer.Flush();

        await message.WritePayloadAsync(stream);
    }
}
