namespace TinyFanControl.Ipc;

/// <summary>
/// Starts looking for the machine's fan controls, in the background: it only reads. Answered with a snapshot whose
/// <see cref="CurrentSnapshotMessage.Discovery"/> tells how it goes.
/// </summary>
public sealed record StartDiscoveryMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.StartDiscovery;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
