namespace TinyFanControl.Ipc;

/// <summary>Stops a search or a test, once a test handed its fan back. Answered with a snapshot.</summary>
public sealed record CancelDiscoveryMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.CancelDiscovery;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
