using System.Text;

namespace FanControl.Ipc;

/// <summary>
/// Opens every connection. The client says hello with its protocol version before its request; the service answers
/// with its own before its response, and only serves a client that speaks its version.
/// </summary>
public sealed record HelloMessage(int ProtocolVersion) : IMessage
{
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.Hello;

    public Task<IMessage> ReadPayloadAsync(Stream stream) => ReadAsync(stream);

    public static Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        return Task.FromResult<IMessage>(new HelloMessage(reader.ReadInt32()));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(ProtocolVersion);
        writer.Flush();
        return Task.CompletedTask;
    }
}
