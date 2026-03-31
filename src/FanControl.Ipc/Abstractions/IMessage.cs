namespace FanControl.Ipc;

public interface IMessage
{
    public enum IpcMessageType : byte
    {
        CurrentSnapshot = 0,
        RequestSnapshot = 1,
        AttachFanCurve = 2,
        DetachFanCurve = 3,
    }

    IpcMessageType Identifier { get; init; }

    Task<IMessage> ReadPayloadAsync(Stream stream);

    Task WritePayloadAsync(Stream stream);
}
