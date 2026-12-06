using System.Text;

namespace FanControl.Ipc;

public sealed class StreamProtocol
{
    /// <summary>Version 1 had no hello. 2: hello, snapshot with backends, control kinds, fan modes and thermal profiles.</summary>
    public const int Version = 2;

    private const string NoHandshakeMessage =
        "The Fan Control service didn't answer the handshake. It is probably older than this app; reinstall the service from the same release.";

    public Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var identifier = (IMessage.IpcMessageType)reader.ReadByte();

        return identifier switch
        {
            IMessage.IpcMessageType.CurrentSnapshot => new CurrentSnapshotMessage([], [], [], [], []).ReadPayloadAsync(stream),
            IMessage.IpcMessageType.RequestSnapshot => new RequestSnapshotMessage().ReadPayloadAsync(stream),
            IMessage.IpcMessageType.SaveFanCurve => SaveFanCurveMessage.ReadAsync(stream),
            IMessage.IpcMessageType.DeleteFanCurve => DeleteFanCurveMessage.ReadAsync(stream),
            IMessage.IpcMessageType.Hello => HelloMessage.ReadAsync(stream),
            IMessage.IpcMessageType.SetFanMode => SetFanModeMessage.ReadAsync(stream),
            IMessage.IpcMessageType.SetThermalProfile => SetThermalProfileMessage.ReadAsync(stream),
            _ => throw new InvalidDataException($"Unknown message type: {identifier}."),
        };
    }

    public async Task WriteAsync(Stream stream, IMessage message)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write((byte)message.Identifier);
        writer.Flush();

        await message.WritePayloadAsync(stream);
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

        IMessage answer;
        try
        {
            await WriteAsync(stream, new HelloMessage(Version));
            await WriteAsync(stream, request);
            await stream.FlushAsync(cancellationToken);
            answer = await ReadAsync(stream).WaitAsync(cancellationToken);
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

        return await ReadAsync(stream).WaitAsync(cancellationToken);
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

        var first = await ReadAsync(stream).WaitAsync(cancellationToken);
        if (first is not HelloMessage hello)
        {
            throw new ProtocolMismatchException("The client didn't start with a hello; it is older than this service.");
        }

        await WriteAsync(stream, new HelloMessage(Version));
        await stream.FlushAsync(cancellationToken);

        if (hello.ProtocolVersion != Version)
        {
            throw new ProtocolMismatchException($"The client speaks protocol version {hello.ProtocolVersion}; this service speaks {Version}.");
        }

        var request = await ReadAsync(stream).WaitAsync(cancellationToken);
        var response = await handle(request);
        await WriteAsync(stream, response);
        await stream.FlushAsync(cancellationToken);
    }
}
