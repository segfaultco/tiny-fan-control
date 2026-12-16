namespace TinyFanControl.Ipc;

/// <summary>Turns the checks for updates that nobody asked for on or off, for everyone on the PC. Answered with a snapshot.</summary>
public sealed record SetUpdateChecksMessage(bool Automatic) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.SetUpdateChecks;

    internal static SetUpdateChecksMessage ReadPayload(BinaryReader reader) => new(reader.ReadBoolean());

    public void WritePayload(BinaryWriter writer) => writer.Write(Automatic);
}
