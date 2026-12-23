using System.IO.Pipes;
using System.Runtime.Versioning;
using Xunit;

namespace TinyFanControl.Ipc.Tests;

/// <summary>Asks a stand-in for the service, over a real pipe whose name no other test or service uses.</summary>
[SupportedOSPlatform("windows")]
public sealed class PipeDaemonClientTests
{
    private readonly string pipeName = $"tinyfancontrol-tests-{Guid.NewGuid():N}";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReturnsTheSnapshotTheServiceAnswersWith()
    {
        IMessage? asked = null;
        var service = ServeOneAsync(request =>
        {
            asked = request;
            return new CurrentSnapshotMessage([new CurrentSnapshotMessage.BackendDto("fake", ProbeResultDto.Supported, "Found.")], [], [], [], []);
        });

        var snapshot = await Client().SetFanModeAsync("fan-1", FanModeDto.Auto, Token);
        await service;

        Assert.Equal(new SetFanModeMessage("fan-1", FanModeDto.Auto), asked);
        Assert.Equal("fake", Assert.Single(snapshot.Backends).Id);
    }

    [Fact]
    public async Task ThrowsTheReasonWhenTheServiceFails()
    {
        var service = ServeOneAsync(_ => new RequestFailedMessage("Fan 'fan-1' was not found."));

        var exception = await Assert.ThrowsAsync<DaemonException>(() => Client().SetFanModeAsync("fan-1", FanModeDto.Auto, Token));
        await service;

        Assert.Equal("Fan 'fan-1' was not found.", exception.Message);
    }

    [Fact]
    public async Task SaysSoWhenTheServiceHangsUp()
    {
        var service = ServeOneAsync(_ => throw new OperationCanceledException());

        var exception = await Assert.ThrowsAsync<DaemonException>(() => Client().GetSnapshotAsync(Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => service);

        Assert.Contains("closed the connection", exception.Message);
    }

    [Fact]
    public async Task SaysSoWhenNoServiceListens()
    {
        var client = new PipeDaemonClient { PipeName = pipeName, ConnectTimeout = TimeSpan.FromMilliseconds(50) };

        var exception = await Assert.ThrowsAsync<DaemonException>(() => client.GetSnapshotAsync(Token));

        Assert.Contains("installed and running", exception.Message);
    }

    [Fact]
    public async Task StopsWaitingWhenItsCallerDoes()
    {
        using var canceled = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().GetSnapshotAsync(canceled.Token));
    }

    [Fact]
    public async Task ReusesOnePipeAcrossMultipleRequestsInASession()
    {
        var requests = 0;
        var service = Task.Run(async () =>
        {
            await using var pipe = ServicePipe.Listen(pipeName);
            await pipe.WaitForConnectionAsync(Token);
            await new StreamProtocol().ServeSessionAsync(
                pipe,
                _ =>
                {
                    requests++;
                    return Task.FromResult<IMessage>(new CurrentSnapshotMessage([new CurrentSnapshotMessage.BackendDto("fake", ProbeResultDto.Supported, "Found.")], [], [], [], []));
                },
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(5),
                Token);
        }, Token);

        using var client = Client();
        for (var i = 0; i < 4; i++)
        {
            var snapshot = await client.GetSnapshotAsync(Token);
            Assert.Equal("fake", Assert.Single(snapshot.Backends).Id);
        }

        client.CloseConnection();
        await service;

        Assert.Equal(4, requests);
    }

    public static TheoryData<IMessage> Commands =>
    [
        new SetFanModeMessage("fan-1", FanModeDto.Auto),
        new InstallUpdateMessage(),
        new TestDiscoveryCandidateMessage(0),
    ];

    /// <summary>The service may have done what it was asked before it went away, so only the user can tell whether to ask again.</summary>
    [Theory]
    [MemberData(nameof(Commands), DisableDiscoveryEnumeration = true)]
    public async Task DoesNotSendACommandAgainWhenTheServiceGoesAwayBeforeItAnswers(IMessage command)
    {
        var received = new List<IMessage>();
        var service = ServeAsync();
        using var client = Client();
        await client.GetSnapshotAsync(Token); // opens the connection that the command then reuses

        await Assert.ThrowsAsync<DaemonException>(() => command switch
        {
            SetFanModeMessage set => client.SetFanModeAsync(set.FanId, set.Mode, Token),
            InstallUpdateMessage => client.InstallUpdateAsync(Token),
            _ => client.TestDiscoveryCandidateAsync(0, Token),
        });

        client.CloseConnection();
        await service;
        Assert.Equal([new RequestSnapshotMessage(), command], received);

        // Takes the command and hangs up without an answer, as a service that crashes; then listens again, as one that restarted.
        async Task ServeAsync()
        {
            for (var run = 0; run < 2; run++)
            {
                await using var pipe = ServicePipe.Listen(pipeName);
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
                if (run == 1)
                    patience.CancelAfter(TimeSpan.FromSeconds(3));

                try
                {
                    await pipe.WaitForConnectionAsync(patience.Token);
                    await new StreamProtocol().ServeSessionAsync(
                        pipe,
                        request =>
                        {
                            received.Add(request);
                            return request is RequestSnapshotMessage || run == 1
                                ? Task.FromResult<IMessage>(new CurrentSnapshotMessage([], [], [], [], []))
                                : throw new IOException("The service crashed.");
                        },
                        TimeSpan.FromSeconds(2),
                        TimeSpan.FromSeconds(5),
                        patience.Token);
                }
                catch (Exception exception) when (exception is IOException or OperationCanceledException)
                {
                }
            }
        }
    }

    [Fact]
    public async Task RetriesASnapshotRequestWhenTheServiceGoesAwayBeforeItAnswers()
    {
        var received = 0;
        var service = Task.Run(async () =>
        {
            for (var run = 0; run < 2; run++)
            {
                await using var pipe = ServicePipe.Listen(pipeName);
                try
                {
                    await pipe.WaitForConnectionAsync(Token);
                    await new StreamProtocol().ServeSessionAsync(
                        pipe,
                        _ =>
                        {
                            received++;
                            if (run == 0 && received == 2)
                                throw new IOException("The service crashed.");

                            return Task.FromResult<IMessage>(new CurrentSnapshotMessage(
                                [new CurrentSnapshotMessage.BackendDto("fake", ProbeResultDto.Supported, "Found.")],
                                [],
                                [],
                                [],
                                []));
                        },
                        TimeSpan.FromSeconds(2),
                        TimeSpan.FromSeconds(5),
                        Token);
                }
                catch (IOException)
                {
                }
            }
        }, Token);

        using var client = Client();
        await client.GetSnapshotAsync(Token); // opens the connection that the next read reuses

        var snapshot = await client.GetSnapshotAsync(Token);

        client.CloseConnection();
        await service;
        Assert.Equal("fake", Assert.Single(snapshot.Backends).Id);
        Assert.Equal(3, received);
    }

    /// <summary>The service disconnects the pipe and waits on it for the next client; one that restarted has a new pipe.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeliversACommandOnceAfterTheServiceClosedAnIdleSession(bool reusesPipe)
    {
        var received = new List<IMessage>();
        var secondListenerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = Task.Run(async () =>
        {
            var pipe = ServicePipe.Listen(pipeName);
            await ServeOneAsync(pipe, request =>
            {
                received.Add(request);
                return new CurrentSnapshotMessage([], [], [], [], []);
            });

            if (reusesPipe)
            {
                pipe.Disconnect();
            }
            else
            {
                await pipe.DisposeAsync();
                pipe = ServicePipe.Listen(pipeName);
            }

            await using var second = pipe;
            secondListenerReady.TrySetResult();
            await second.WaitForConnectionAsync(Token);
            await new StreamProtocol().ServeSessionAsync(
                second,
                request =>
                {
                    received.Add(request);
                    return Task.FromResult<IMessage>(new CurrentSnapshotMessage(
                        [new CurrentSnapshotMessage.BackendDto("fake", ProbeResultDto.Supported, "Found.")],
                        [],
                        [],
                        [],
                        []));
                },
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(5),
                Token);
        }, Token);

        using var client = Client();
        await client.GetSnapshotAsync(Token);
        await secondListenerReady.Task.WaitAsync(Token);

        var command = new SetFanModeMessage("fan-1", FanModeDto.Auto);
        var snapshot = await client.SetFanModeAsync(command.FanId, command.Mode, Token);

        client.CloseConnection();
        await service;
        Assert.Equal("fake", Assert.Single(snapshot.Backends).Id);
        Assert.Equal([new RequestSnapshotMessage(), command], received);
    }

    private PipeDaemonClient Client() => new() { PipeName = pipeName };

    /// <summary>Serves one client, which it hangs up on soon after its first request.</summary>
    private async Task ServeOneAsync(Func<IMessage, IMessage> handle)
    {
        await using var pipe = ServicePipe.Listen(pipeName);
        await ServeOneAsync(pipe, handle);
    }

    private static async Task ServeOneAsync(NamedPipeServerStream pipe, Func<IMessage, IMessage> handle)
    {
        await pipe.WaitForConnectionAsync(Token);
        await new StreamProtocol().ServeSessionAsync(pipe, request => Task.FromResult(handle(request)), TimeSpan.FromSeconds(2), idlePatience: TimeSpan.FromMilliseconds(20), Token);
    }
}
