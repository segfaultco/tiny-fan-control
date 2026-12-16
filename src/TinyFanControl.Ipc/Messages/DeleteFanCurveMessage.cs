namespace TinyFanControl.Ipc;

/// <summary>Removes a fan curve; its fans go back to their firmware (Auto). Answered with a snapshot.</summary>
public sealed record DeleteFanCurveMessage(string CurveId) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.DeleteFanCurve;

    internal static DeleteFanCurveMessage ReadPayload(BinaryReader reader) => new(reader.ReadString());

    public void WritePayload(BinaryWriter writer) => writer.Write(CurveId);
}
