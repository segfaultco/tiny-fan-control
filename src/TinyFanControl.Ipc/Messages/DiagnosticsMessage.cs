namespace TinyFanControl.Ipc;

/// <summary>What the service tells about itself and the hardware.</summary>
/// <param name="Report">Text for people. Cut to <see cref="MaxReportLength"/> when it is longer.</param>
public sealed record DiagnosticsMessage(string Report) : IMessage
{
    /// <summary>Fits a message however the text encodes: after its length, no character takes more than three bytes.</summary>
    internal const int MaxReportLength = (StreamProtocol.MaxPayloadLength - 5) / 3;

    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.Diagnostics;

    internal static DiagnosticsMessage ReadPayload(BinaryReader reader) => new(reader.ReadString());

    public void WritePayload(BinaryWriter writer) =>
        writer.Write(Report.Length <= MaxReportLength ? Report : Report[..MaxReportLength]);
}
