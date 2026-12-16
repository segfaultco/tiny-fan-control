namespace TinyFanControl.Ipc;

/// <summary>Looks for a newer version. Answered with a snapshot, whose <see cref="UpdateStatusDto"/> then tells how it goes.</summary>
public sealed record CheckForUpdatesMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.CheckForUpdates;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
