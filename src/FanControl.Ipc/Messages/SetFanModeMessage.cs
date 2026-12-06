using System.Text;

namespace FanControl.Ipc;

/// <summary>Leaves a fan to its firmware, or lets its curve drive it. Answered with a snapshot.</summary>
public sealed record SetFanModeMessage(string FanId, FanModeDto Mode) : IMessage
{
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.SetFanMode;

    public Task<IMessage> ReadPayloadAsync(Stream stream) => ReadAsync(stream);

    public static Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var fanId = reader.ReadString();
        var mode = (FanModeDto)reader.ReadByte();

        return Task.FromResult<IMessage>(new SetFanModeMessage(fanId, mode));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(FanId);
        writer.Write((byte)Mode);
        writer.Flush();
        return Task.CompletedTask;
    }
}
