using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace TinyFanControl.Ipc;

public sealed class StreamProtocol
{
    /// <summary>
    /// The wire format's version, which the hello carries. It stays 1 until TinyFanControl is released; from then on, every
    /// change to the format bumps it.
    /// </summary>
    public const int Version = 1;

    // They are installed together, so they only differ when one still runs from before an update.

    private const string OlderServiceAdvice = "Restart Windows to finish an update, or reinstall TinyFanControl.";

    private const string NewerServiceAdvice = "Exit TinyFanControl from its tray icon and open it again.";

    private const string NoHandshakeMessage =
        $"The TinyFanControl service closed the connection without answering the handshake. {OlderServiceAdvice}";

    /// <summary>A message is its type (a byte), its payload's length (an int), and the payload.</summary>
    private const int HeaderLength = sizeof(byte) + sizeof(int);

    /// <summary>Far more than any message needs; a longer one is refused rather than read into memory.</summary>
    internal const int MaxPayloadLength = 1024 * 1024;

    /// <summary>Caps the retained serialization buffer so a huge one-off diagnostics payload doesn't stay resident.</summary>
    private const int MaxCachedBufferCapacity = 64 * 1024;

    private MemoryStream? _cachedWriteBuffer;

    public async Task<IMessage> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = ArrayPool<byte>.Shared.Rent(HeaderLength);
        try
        {
            await stream.ReadExactlyAsync(header.AsMemory(0, HeaderLength), cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync(stream, (IMessage.IpcMessageType)header[0], BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(byte))), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
    }

    /// <summary>Reads the next message, or returns <see langword="null"/> when the peer closed cleanly before the next frame.</summary>
    internal async Task<IMessage?> TryReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = ArrayPool<byte>.Shared.Rent(HeaderLength);
        try
        {
            var firstRead = await stream.ReadAsync(header.AsMemory(0, HeaderLength), cancellationToken).ConfigureAwait(false);
            if (firstRead == 0)
            {
                return null;
            }

            if (firstRead < HeaderLength)
            {
                await stream.ReadExactlyAsync(header.AsMemory(firstRead, HeaderLength - firstRead), cancellationToken).ConfigureAwait(false);
            }

            return await ReadBodyAsync(stream, (IMessage.IpcMessageType)header[0], BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(byte))), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
    }

    private static async Task<IMessage> ReadBodyAsync(Stream stream, IMessage.IpcMessageType identifier, int length, CancellationToken cancellationToken)
    {
        if (length is < 0 or > MaxPayloadLength)
        {
            throw new InvalidDataException($"Invalid message length: {length}.");
        }

        if (length == 0)
        {
            return identifier switch
            {
                IMessage.IpcMessageType.RequestSnapshot => new RequestSnapshotMessage(),
                IMessage.IpcMessageType.RequestDiagnostics => new RequestDiagnosticsMessage(),
                IMessage.IpcMessageType.CheckForUpdates => new CheckForUpdatesMessage(),
                IMessage.IpcMessageType.InstallUpdate => new InstallUpdateMessage(),
                IMessage.IpcMessageType.StartDiscovery => new StartDiscoveryMessage(),
                IMessage.IpcMessageType.CancelDiscovery => new CancelDiscoveryMessage(),
                IMessage.IpcMessageType.StartHeaderCheck => new StartHeaderCheckMessage(),
                IMessage.IpcMessageType.CancelHeaderCheck => new CancelHeaderCheckMessage(),
                _ => ReadPayload(identifier, new BinaryReader(Stream.Null)),
            };
        }

        var payload = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            await stream.ReadExactlyAsync(payload.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
            using var reader = new BinaryReader(new MemoryStream(payload, 0, length, writable: false), Encoding.UTF8, leaveOpen: false);
            return ReadPayload(identifier, reader);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <remarks>In one write. A snapshot has hundreds of small fields, and a pipe write each is most of a request's cost.</remarks>
    public async Task WriteAsync(Stream stream, IMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        var buffer = RentWriteBuffer();
        try
        {
            WriteFrame(buffer, message);
            await stream.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReturnWriteBuffer(buffer);
        }
    }

    /// <summary>Writes two messages back-to-back in a single pipe write (e.g., Hello + initial request).</summary>
    internal async Task WriteTwoAsync(Stream stream, IMessage first, IMessage second, CancellationToken cancellationToken = default)
    {
        var buffer = RentWriteBuffer();
        try
        {
            WriteFrame(buffer, first);
            WriteFrame(buffer, second);
            await stream.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReturnWriteBuffer(buffer);
        }
    }

    private static void WriteFrame(MemoryStream buffer, IMessage message)
    {
        var start = (int)buffer.Position;
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)message.Identifier);
        writer.Write(0); // the length, once it is known
        message.WritePayload(writer);
        writer.Flush();

        var end = (int)buffer.Position;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.GetBuffer().AsSpan(start + sizeof(byte), sizeof(int)), end - start - HeaderLength);
    }

    private MemoryStream RentWriteBuffer()
    {
        var buffer = Interlocked.Exchange(ref _cachedWriteBuffer, null) ?? new MemoryStream(4096);
        buffer.Position = 0;
        buffer.SetLength(0);
        return buffer;
    }

    private void ReturnWriteBuffer(MemoryStream buffer)
    {
        if (buffer.Capacity <= MaxCachedBufferCapacity)
        {
            Interlocked.Exchange(ref _cachedWriteBuffer, buffer);
        }
    }

    /// <summary>
    /// Sends one request on a fresh connection and reads the answer: hello and request out, hello and response back.
    /// </summary>
    /// <exception cref="ProtocolMismatchException">
    /// Thrown when the service answers with another version, or closes the connection without a hello.
    /// </exception>
    public async Task<IMessage> RequestAsync(Stream stream, IMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(request);

        // Reads ahead, for the same reason that messages are written at once.
        var answers = new BufferedStream(stream);
        return await RequestWithHandshakeAsync(stream, answers, request, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<IMessage> RequestWithHandshakeAsync(Stream writeStream, Stream readStream, IMessage request, CancellationToken cancellationToken)
    {
        IMessage answer;
        try
        {
            await WriteTwoAsync(writeStream, new HelloMessage(Version), request, cancellationToken).ConfigureAwait(false);
            answer = await ReadAsync(readStream, cancellationToken).ConfigureAwait(false);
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
                $"The TinyFanControl service is {difference} than this app (protocol version {hello.ProtocolVersion}, not {Version}). {advice}");
        }

        return await ReadAsync(readStream, cancellationToken).ConfigureAwait(false);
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

        var incoming = new BufferedStream(stream);
        var first = await ReadAsync(incoming, cancellationToken).ConfigureAwait(false);
        if (first is not HelloMessage hello)
        {
            throw new ProtocolMismatchException("The client didn't start with a hello.");
        }

        await WriteAsync(stream, new HelloMessage(Version), cancellationToken).ConfigureAwait(false);

        if (hello.ProtocolVersion != Version)
        {
            throw new ProtocolMismatchException($"The client speaks protocol version {hello.ProtocolVersion}; this service speaks {Version}.");
        }

        var request = await ReadAsync(incoming, cancellationToken).ConfigureAwait(false);
        var response = await handle(request).ConfigureAwait(false);
        await WriteAsync(stream, response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Serves a persistent connection: performs the hello handshake once, then answers requests until the client closes
    /// the pipe cleanly or stops answering within <paramref name="idlePatience"/>.
    /// </summary>
    public async Task ServeSessionAsync(
        Stream stream,
        Func<IMessage, Task<IMessage>> handle,
        TimeSpan handshakePatience,
        TimeSpan idlePatience,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(handle);

        var incoming = new BufferedStream(stream);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        patience.CancelAfter(handshakePatience);
        var first = await TryReadAsync(incoming, patience.Token).ConfigureAwait(false);
        if (first is null)
        {
            return;
        }

        if (first is not HelloMessage hello)
        {
            throw new ProtocolMismatchException("The client didn't start with a hello.");
        }

        await WriteAsync(stream, new HelloMessage(Version), patience.Token).ConfigureAwait(false);

        if (hello.ProtocolVersion != Version)
        {
            throw new ProtocolMismatchException($"The client speaks protocol version {hello.ProtocolVersion}; this service speaks {Version}.");
        }

        var isFirstRequest = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            patience.CancelAfter(isFirstRequest ? handshakePatience : idlePatience);
            IMessage? request;
            try
            {
                request = await TryReadAsync(incoming, patience.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!isFirstRequest && !cancellationToken.IsCancellationRequested)
            {
                // Idle persistent client went quiet; close quietly rather than logging a timeout warning.
                return;
            }

            if (request is null)
            {
                return;
            }

            isFirstRequest = false;
            patience.CancelAfter(Timeout.InfiniteTimeSpan);
            var response = await handle(request).ConfigureAwait(false);

            patience.CancelAfter(handshakePatience);
            await WriteAsync(stream, response, patience.Token).ConfigureAwait(false);
        }
    }

    private static IMessage ReadPayload(IMessage.IpcMessageType identifier, BinaryReader reader) => identifier switch
    {
        IMessage.IpcMessageType.Hello => HelloMessage.ReadPayload(reader),
        IMessage.IpcMessageType.RequestSnapshot => new RequestSnapshotMessage(),
        IMessage.IpcMessageType.CurrentSnapshot => CurrentSnapshotMessage.ReadPayload(reader),
        IMessage.IpcMessageType.RequestFailed => RequestFailedMessage.ReadPayload(reader),
        IMessage.IpcMessageType.SaveFanCurve => SaveFanCurveMessage.ReadPayload(reader),
        IMessage.IpcMessageType.DeleteFanCurve => DeleteFanCurveMessage.ReadPayload(reader),
        IMessage.IpcMessageType.SetFanMode => SetFanModeMessage.ReadPayload(reader),
        IMessage.IpcMessageType.SetThermalProfile => SetThermalProfileMessage.ReadPayload(reader),
        IMessage.IpcMessageType.IdentifyFan => IdentifyFanMessage.ReadPayload(reader),
        IMessage.IpcMessageType.RequestDiagnostics => new RequestDiagnosticsMessage(),
        IMessage.IpcMessageType.Diagnostics => DiagnosticsMessage.ReadPayload(reader),
        IMessage.IpcMessageType.CheckForUpdates => new CheckForUpdatesMessage(),
        IMessage.IpcMessageType.InstallUpdate => new InstallUpdateMessage(),
        IMessage.IpcMessageType.SetUpdateChecks => SetUpdateChecksMessage.ReadPayload(reader),
        IMessage.IpcMessageType.StartDiscovery => new StartDiscoveryMessage(),
        IMessage.IpcMessageType.TestDiscoveryCandidate => TestDiscoveryCandidateMessage.ReadPayload(reader),
        IMessage.IpcMessageType.AcceptDiscoveryCandidate => AcceptDiscoveryCandidateMessage.ReadPayload(reader),
        IMessage.IpcMessageType.CancelDiscovery => new CancelDiscoveryMessage(),
        IMessage.IpcMessageType.StartHeaderCheck => new StartHeaderCheckMessage(),
        IMessage.IpcMessageType.CancelHeaderCheck => new CancelHeaderCheckMessage(),
        _ => throw new InvalidDataException($"Unknown message type: {identifier}."),
    };
}
