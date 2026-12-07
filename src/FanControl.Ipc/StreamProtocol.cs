using System.Buffers.Binary;

namespace FanControl.Ipc;

public sealed class StreamProtocol
{
    /// <summary>Version 1 had no hello. 2: hello, snapshot with backends, control kinds, fan modes and thermal profiles.</summary>
    public const int Version = 2;

    private const string NoHandshakeMessage =
        "The Fan Control service didn't answer the handshake. It is probably older than this app; reinstall the service from the same release.";

    /// <summary>A message is its type (a byte), its payload's length (an int), and the payload.</summary>
    private const int HeaderLength = sizeof(byte) + sizeof(int);

    /// <summary>Far more than any message needs; a longer one is refused rather than read into memory.</summary>
    private const int MaxPayloadLength = 1024 * 1024;

    public async Task<IMessage> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[HeaderLength];
        await stream.ReadExactlyAsync(header, cancellationToken);

        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(byte)));
        if (length is < 0 or > MaxPayloadLength)
        {
            throw new InvalidDataException($"Invalid message length: {length}.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return await ReadPayloadAsync((IMessage.IpcMessageType)header[0], new MemoryStream(payload));
    }

    /// <remarks>In one write. A snapshot has hundreds of small fields, and a pipe write each is most of a request's cost.</remarks>
    public async Task WriteAsync(Stream stream, IMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        using var buffer = new MemoryStream();
        buffer.SetLength(HeaderLength);
        buffer.Position = HeaderLength;
        await message.WritePayloadAsync(buffer);

        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        bytes.Span[0] = (byte)message.Identifier;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.Span[sizeof(byte)..], bytes.Length - HeaderLength);

        await stream.WriteAsync(bytes, cancellationToken);
    }

    /// <summary>
    /// Sends one request on a fresh connection and reads the answer: hello and request out, hello and response back.
    /// </summary>
    /// <exception cref="ProtocolMismatchException">
    /// Thrown when the service answers with another version, or closes the connection without a hello, which is what a
    /// service from before the hello does.
    /// </exception>
    public async Task<IMessage> RequestAsync(Stream stream, IMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(request);

        // Reads ahead, for the same reason that messages are written at once.
        var answers = new BufferedStream(stream);
        IMessage answer;
        try
        {
            await WriteAsync(stream, new HelloMessage(Version), cancellationToken);
            await WriteAsync(stream, request, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            answer = await ReadAsync(answers, cancellationToken);
        }
        catch (IOException exception) when (exception is not ProtocolMismatchException)
        {
            throw new ProtocolMismatchException(NoHandshakeMessage);
        }

        if (answer is not HelloMessage hello)
        {
            throw new ProtocolMismatchException(NoHandshakeMessage);
        }

        if (hello.ProtocolVersion != Version)
        {
            throw new ProtocolMismatchException(
                $"The Fan Control service speaks protocol version {hello.ProtocolVersion}, but this app needs version {Version}. Reinstall the service from the same release.");
        }

        return await ReadAsync(answers, cancellationToken);
    }

    /// <summary>
    /// Serves one connection: reads the client's hello, answers with this side's, then reads the request and writes what
    /// <paramref name="handle"/> returns. A client on another version only gets the hello, so it can tell the user.
    /// </summary>
    /// <exception cref="ProtocolMismatchException">Thrown when the client speaks another version or didn't say hello.</exception>
    public async Task ServeAsync(Stream stream, Func<IMessage, Task<IMessage>> handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(handle);

        var first = await ReadAsync(stream, cancellationToken);
        if (first is not HelloMessage hello)
        {
            throw new ProtocolMismatchException("The client didn't start with a hello; it is older than this service.");
        }

        await WriteAsync(stream, new HelloMessage(Version), cancellationToken);
        await stream.FlushAsync(cancellationToken);

        if (hello.ProtocolVersion != Version)
        {
            throw new ProtocolMismatchException($"The client speaks protocol version {hello.ProtocolVersion}; this service speaks {Version}.");
        }

        var request = await ReadAsync(stream, cancellationToken);
        var response = await handle(request);
        await WriteAsync(stream, response, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static Task<IMessage> ReadPayloadAsync(IMessage.IpcMessageType identifier, Stream payload)
    {
        return identifier switch
        {
            IMessage.IpcMessageType.CurrentSnapshot => new CurrentSnapshotMessage([], [], [], [], []).ReadPayloadAsync(payload),
            IMessage.IpcMessageType.RequestSnapshot => new RequestSnapshotMessage().ReadPayloadAsync(payload),
            IMessage.IpcMessageType.SaveFanCurve => SaveFanCurveMessage.ReadAsync(payload),
            IMessage.IpcMessageType.DeleteFanCurve => DeleteFanCurveMessage.ReadAsync(payload),
            IMessage.IpcMessageType.Hello => HelloMessage.ReadAsync(payload),
            IMessage.IpcMessageType.SetFanMode => SetFanModeMessage.ReadAsync(payload),
            IMessage.IpcMessageType.SetThermalProfile => SetThermalProfileMessage.ReadAsync(payload),
            _ => throw new InvalidDataException($"Unknown message type: {identifier}."),
        };
    }
}
