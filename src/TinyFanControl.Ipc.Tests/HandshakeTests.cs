using Xunit;

namespace TinyFanControl.Ipc.Tests;

public sealed class HandshakeTests
{
    private static readonly StreamProtocol Protocol = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestAsync_SaysHelloBeforeTheRequest()
    {
        var connection = new Connection(await BytesOf(new HelloMessage(StreamProtocol.Version), new RequestSnapshotMessage()));

        await Protocol.RequestAsync(connection, new DeleteFanCurveMessage("curve-1"), Token);

        Assert.Equal(await BytesOf(new HelloMessage(StreamProtocol.Version), new DeleteFanCurveMessage("curve-1")), connection.Sent.ToArray());
    }

    [Fact]
    public async Task RequestAsync_ReturnsTheResponseAfterTheServicesHello()
    {
        var connection = new Connection(await BytesOf(new HelloMessage(StreamProtocol.Version), new DeleteFanCurveMessage("answer")));

        var response = await Protocol.RequestAsync(connection, new RequestSnapshotMessage(), Token);

        Assert.Equal(new DeleteFanCurveMessage("answer"), response);
    }

    [Theory]
    [InlineData(1, "newer than this app", "open it again")]
    [InlineData(-1, "older than this app", "Restart Windows")]
    public async Task RequestAsync_RefusesAServiceOnAnotherVersion(int difference, string reason, string advice)
    {
        var connection = new Connection(await BytesOf(new HelloMessage(StreamProtocol.Version + difference)));

        var exception = await Assert.ThrowsAsync<ProtocolMismatchException>(
            () => Protocol.RequestAsync(connection, new RequestSnapshotMessage(), Token));

        Assert.Contains($"version {StreamProtocol.Version + difference}", exception.Message);
        Assert.Contains(reason, exception.Message);
        Assert.Contains(advice, exception.Message);
    }

    [Fact]
    public async Task RequestAsync_RefusesAServiceThatClosesWithoutHello()
    {
        var connection = new Connection([]);

        var exception = await Assert.ThrowsAsync<ProtocolMismatchException>(
            () => Protocol.RequestAsync(connection, new RequestSnapshotMessage(), Token));

        Assert.Contains("without answering the handshake", exception.Message);
    }

    [Fact]
    public async Task ServeSessionAsync_AnswersHelloThenTheResponse()
    {
        var connection = new Connection(await BytesOf(new HelloMessage(StreamProtocol.Version), new DeleteFanCurveMessage("curve-1")));
        IMessage? handled = null;

        await ServeAsync(connection, request => Task.FromResult<IMessage>(new DeleteFanCurveMessage(((DeleteFanCurveMessage)(handled = request)).CurveId + "-done")));

        Assert.Equal(new DeleteFanCurveMessage("curve-1"), handled);
        Assert.Equal(await BytesOf(new HelloMessage(StreamProtocol.Version), new DeleteFanCurveMessage("curve-1-done")), connection.Sent.ToArray());
    }

    /// <summary>On a pipe, each write is a system call: field by field, a snapshot took hundreds.</summary>
    [Fact]
    public async Task ServeSessionAsync_WritesEachMessageAtOnce()
    {
        var connection = new Connection(await BytesOf(new HelloMessage(StreamProtocol.Version), new RequestSnapshotMessage()));
        var snapshot = new CurrentSnapshotMessage([new CurrentSnapshotMessage.BackendDto("lhm", ProbeResultDto.Supported, "Found.")], [], [], [], []);

        await ServeAsync(connection, _ => Task.FromResult<IMessage>(snapshot));

        Assert.Equal(2, connection.Writes); // the hello and the snapshot
    }

    [Fact]
    public async Task ServeSessionAsync_OnlySaysHelloToAClientOnAnotherVersion()
    {
        var connection = new Connection(await BytesOf(new HelloMessage(StreamProtocol.Version - 1), new RequestSnapshotMessage()));
        var handled = false;

        await Assert.ThrowsAsync<ProtocolMismatchException>(() => ServeAsync(connection, Handle));

        Assert.False(handled);
        Assert.Equal(await BytesOf(new HelloMessage(StreamProtocol.Version)), connection.Sent.ToArray());

        Task<IMessage> Handle(IMessage request)
        {
            handled = true;
            return Task.FromResult(request);
        }
    }

    [Fact]
    public async Task ServeSessionAsync_RefusesAClientWithoutHello()
    {
        var connection = new Connection(await BytesOf(new RequestSnapshotMessage()));

        await Assert.ThrowsAsync<ProtocolMismatchException>(() => ServeAsync(connection, Task.FromResult));

        Assert.Empty(connection.Sent.ToArray());
    }

    private static Task ServeAsync(Connection connection, Func<IMessage, Task<IMessage>> handle) =>
        Protocol.ServeSessionAsync(connection, handle, handshakePatience: TimeSpan.FromSeconds(10), idlePatience: TimeSpan.FromSeconds(10), Token);

    private static async Task<byte[]> BytesOf(params IMessage[] messages)
    {
        await using var stream = new MemoryStream();
        foreach (var message in messages)
        {
            await Protocol.WriteAsync(stream, message);
        }

        return stream.ToArray();
    }

    /// <summary>One end of a connection: it reads what the other end sent, and keeps what it writes.</summary>
    private sealed class Connection(byte[] received) : Stream
    {
        private readonly MemoryStream input = new(received);

        public MemoryStream Sent { get; } = new();

        public int Writes { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);

        public override void Write(byte[] buffer, int offset, int count)
        {
            Sent.Write(buffer, offset, count);
            Writes++;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
