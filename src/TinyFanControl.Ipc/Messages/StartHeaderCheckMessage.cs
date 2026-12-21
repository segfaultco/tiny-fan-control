namespace TinyFanControl.Ipc;

/// <summary>
/// Starts checking the fan headers, in the background: each fan that can be driven but reads 0 RPM runs at full speed
/// for a few seconds, one at a time, then goes back to its curve. Answered with a snapshot whose
/// <see cref="CurrentSnapshotMessage.HeaderCheck"/> tells how it goes.
/// </summary>
public sealed record StartHeaderCheckMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.StartHeaderCheck;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
