namespace TinyFanControl.Ipc;

/// <summary>
/// Installs the latest version, if it is newer. Answered with a snapshot, whose <see cref="UpdateStatusDto"/> then tells
/// how it goes. It doesn't say which version or from where, because anyone on the PC may send it.
/// </summary>
public sealed record InstallUpdateMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.InstallUpdate;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
