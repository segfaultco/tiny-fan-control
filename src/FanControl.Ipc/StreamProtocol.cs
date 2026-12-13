using System.Buffers.Binary;

namespace FanControl.Ipc;

public sealed class StreamProtocol
{
    /// <summary>
    /// The wire format's version, which the hello carries. It stays 1 until Fan Control is released; from then on, every
    /// change to the format bumps it.
    /// </summary>
    public const int Version = 1;

    // They are installed together, so they only differ when one still runs from before an update.

    private const string OlderServiceAdvice = "Restart Windows to finish an update, or reinstall Fan Control.";

    private const string NewerServiceAdvice = "Exit Fan Control from its tray icon and open it again.";

    private const string NoHandshakeMessage =
        $"The Fan Control service didn't answer the handshake. It is probably older than this app. {OlderServiceAdvice}";

    /// <summary>A message is its type (a byte), its payload's length (an int), and the payload.</summary>
    private const int HeaderLength = sizeof(byte) + sizeof(int);

    /// <summary>Far more than any message needs; a longer one is refused rather than read into memory.</summary>
    internal const int MaxPayloadLength = 1024 * 1024;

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

        using var reader = new BinaryReader(new MemoryStream(payload));
        return ReadPayload((IMessage.IpcMessageType)header[0], reader);
    }

    /// <remarks>In one write. A snapshot has hundreds of small fields, and a pipe write each is most of a request's cost.</remarks>
    public async Task WriteAsync(Stream stream, IMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((byte)message.Identifier);
        writer.Write(0); // the length, once it is known
        message.WritePayload(writer);

        var length = (int)buffer.Length;
        writer.Seek(sizeof(byte), SeekOrigin.Begin);
        writer.Write(length - HeaderLength);

        await stream.WriteAsync(buffer.GetBuffer().AsMemory(0, length), cancellationToken);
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
            answer = await ReadAsync(answers, cancellationToken);
        }
        catch (IOException)
        {
            throw new ProtocolMismatchException(NoHandshakeMessage);
        }

        if (answer is not HelloMessage hello)
        {
            throw new ProtocolMismatchException(NoHandshakeMessage);
        }

        if (hello.ProtocolVersion != Version)
        {
            var (difference, advice) = hello.ProtocolVersion < Version ? ("older", OlderServiceAdvice) : ("newer", NewerServiceAdvice);
            throw new ProtocolMismatchException(
                $"The Fan Control service is {difference} than this app (protocol version {hello.ProtocolVersion}, not {Version}). {advice}");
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

        if (hello.ProtocolVersion != Version)
        {
            throw new ProtocolMismatchException($"The client speaks protocol version {hello.ProtocolVersion}; this service speaks {Version}.");
        }

        var request = await ReadAsync(stream, cancellationToken);
        var response = await handle(request);
        await WriteAsync(stream, response, cancellationToken);
    }

    private static IMessage ReadPayload(IMessage.IpcMessageType identifier, BinaryReader reader) => identifier switch
    {
        IMessage.IpcMessageType.CurrentSnapshot => CurrentSnapshotMessage.ReadPayload(reader),
        IMessage.IpcMessageType.RequestSnapshot => new RequestSnapshotMessage(),
        IMessage.IpcMessageType.SaveFanCurve => SaveFanCurveMessage.ReadPayload(reader),
        IMessage.IpcMessageType.DeleteFanCurve => DeleteFanCurveMessage.ReadPayload(reader),
        IMessage.IpcMessageType.Hello => HelloMessage.ReadPayload(reader),
        IMessage.IpcMessageType.SetFanMode => SetFanModeMessage.ReadPayload(reader),
        IMessage.IpcMessageType.SetThermalProfile => SetThermalProfileMessage.ReadPayload(reader),
        IMessage.IpcMessageType.IdentifyFan => IdentifyFanMessage.ReadPayload(reader),
        IMessage.IpcMessageType.RequestFailed => RequestFailedMessage.ReadPayload(reader),
        IMessage.IpcMessageType.RequestDiagnostics => new RequestDiagnosticsMessage(),
        IMessage.IpcMessageType.Diagnostics => DiagnosticsMessage.ReadPayload(reader),
        IMessage.IpcMessageType.CheckForUpdates => new CheckForUpdatesMessage(),
        IMessage.IpcMessageType.InstallUpdate => new InstallUpdateMessage(),
        IMessage.IpcMessageType.SetUpdateChecks => SetUpdateChecksMessage.ReadPayload(reader),
        IMessage.IpcMessageType.StartDiscovery => new StartDiscoveryMessage(),
        IMessage.IpcMessageType.TestDiscoveryCandidate => TestDiscoveryCandidateMessage.ReadPayload(reader),
        IMessage.IpcMessageType.AcceptDiscoveryCandidate => AcceptDiscoveryCandidateMessage.ReadPayload(reader),
        IMessage.IpcMessageType.CancelDiscovery => new CancelDiscoveryMessage(),
        _ => throw new InvalidDataException($"Unknown message type: {identifier}."),
    };
}
