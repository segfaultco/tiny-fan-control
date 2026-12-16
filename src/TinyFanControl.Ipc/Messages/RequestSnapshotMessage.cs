namespace TinyFanControl.Ipc;

public sealed record RequestSnapshotMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.RequestSnapshot;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
