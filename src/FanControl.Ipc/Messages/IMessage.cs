namespace FanControl.Ipc;

public interface IMessage
{
    public enum IpcMessageType : byte
    {
        CurrentSnapshot = 0,
        RequestSnapshot = 1,
        // 2 and 3 carried per-fan curve attach/detach before curves had names; kept unused so an old peer fails loudly.
        SaveFanCurve = 4,
        DeleteFanCurve = 5,
        Hello = 6,
        SetFanMode = 7,
        SetThermalProfile = 8,
    }

    IpcMessageType Identifier { get; init; }

    Task<IMessage> ReadPayloadAsync(Stream stream);

    Task WritePayloadAsync(Stream stream);
}
