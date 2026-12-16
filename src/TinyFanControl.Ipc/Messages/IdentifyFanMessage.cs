namespace TinyFanControl.Ipc;

/// <summary>
/// Runs a fan at full speed for up to a minute, so that someone can tell which one it is. Null ends it now. Answered
/// with a snapshot.
/// </summary>
public sealed record IdentifyFanMessage(string? FanId) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.IdentifyFan;

    internal static IdentifyFanMessage ReadPayload(BinaryReader reader) => new(WireFormat.ReadNullableString(reader));

    public void WritePayload(BinaryWriter writer) => WireFormat.WriteNullableString(writer, FanId);
}
