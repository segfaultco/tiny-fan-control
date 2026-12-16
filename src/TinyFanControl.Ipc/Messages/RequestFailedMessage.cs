namespace TinyFanControl.Ipc;

/// <summary>Answers a request the service couldn't do, e.g. for an unknown fan.</summary>
/// <param name="Reason">Why, in a sentence for the user.</param>
public sealed record RequestFailedMessage(string Reason) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.RequestFailed;

    internal static RequestFailedMessage ReadPayload(BinaryReader reader) => new(reader.ReadString());

    public void WritePayload(BinaryWriter writer) => writer.Write(Reason);
}
