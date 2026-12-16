namespace TinyFanControl.Ipc;

/// <summary>Leaves a fan to its firmware, or lets its curve drive it. Answered with a snapshot.</summary>
public sealed record SetFanModeMessage(string FanId, FanModeDto Mode) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.SetFanMode;

    internal static SetFanModeMessage ReadPayload(BinaryReader reader)
    {
        var fanId = reader.ReadString();
        var mode = (FanModeDto)reader.ReadByte();

        return new SetFanModeMessage(fanId, mode);
    }

    public void WritePayload(BinaryWriter writer)
    {
        writer.Write(FanId);
        writer.Write((byte)Mode);
    }
}
