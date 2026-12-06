using System.Text;

namespace FanControl.Ipc;

/// <summary>Removes a fan curve; its fans go back to their firmware (Auto). Answered with a snapshot.</summary>
public sealed record DeleteFanCurveMessage(string CurveId) : IMessage
{
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.DeleteFanCurve;

    public Task<IMessage> ReadPayloadAsync(Stream stream) => ReadAsync(stream);

    public static Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        return Task.FromResult<IMessage>(new DeleteFanCurveMessage(reader.ReadString()));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(CurveId);
        writer.Flush();
        return Task.CompletedTask;
    }
}
