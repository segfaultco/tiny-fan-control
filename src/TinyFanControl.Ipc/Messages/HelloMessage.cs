namespace TinyFanControl.Ipc;

/// <summary>
/// Opens every connection. The client says hello with its protocol version before its request; the service answers
/// with its own before its response, and only serves a client that speaks its version.
/// </summary>
public sealed record HelloMessage(int ProtocolVersion) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.Hello;

    internal static HelloMessage ReadPayload(BinaryReader reader) => new(reader.ReadInt32());

    public void WritePayload(BinaryWriter writer) => writer.Write(ProtocolVersion);
}
