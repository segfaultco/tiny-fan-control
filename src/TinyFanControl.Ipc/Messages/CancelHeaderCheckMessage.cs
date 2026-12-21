namespace TinyFanControl.Ipc;

/// <summary>Stops a check of the fan headers, handing the fan it runs back to its curve. Answered with a snapshot.</summary>
public sealed record CancelHeaderCheckMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.CancelHeaderCheck;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
