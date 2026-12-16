using System.Runtime.Versioning;
using Xunit;

namespace FanControl.Ipc.Tests;

/// <summary>Asks a stand-in for the service, over a real pipe whose name no other test or service uses.</summary>
[SupportedOSPlatform("windows")]
public sealed class PipeDaemonClientTests
{
    private readonly string pipeName = $"fancontrol-tests-{Guid.NewGuid():N}";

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

    private PipeDaemonClient Client() => new() { PipeName = pipeName };

    private async Task ServeOneAsync(Func<IMessage, IMessage> handle)
    {
        await using var pipe = ServicePipe.Listen(pipeName);
        await pipe.WaitForConnectionAsync(Token);
        await new StreamProtocol().ServeAsync(pipe, request => Task.FromResult(handle(request)), Token);
    }
}
