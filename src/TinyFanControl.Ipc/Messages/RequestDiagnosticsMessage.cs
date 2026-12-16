namespace TinyFanControl.Ipc;

/// <summary>Asks what the service knows about itself and the hardware. Answered with a <see cref="DiagnosticsMessage"/>.</summary>
public sealed record RequestDiagnosticsMessage : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.RequestDiagnostics;

    public void WritePayload(BinaryWriter writer)
    {
    }
}
