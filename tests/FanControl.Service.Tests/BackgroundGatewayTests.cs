using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FanControl.App.Hardware;
using FanControl.Core.Hardware;
using FanControl.Ipc;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FanControl.Service.Tests;

/// <summary>Drives a real gateway over a real pipe, whose name no other test or service uses.</summary>
[SupportedOSPlatform("windows")]
public sealed class BackgroundGatewayTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly string pipeName = $"fancontrol-tests-{Guid.NewGuid():N}";
    private readonly StreamProtocol protocol = new();
    private readonly ErrorCounter errors = new();
    private readonly BackgroundGateway gateway;

    public BackgroundGatewayTests()
    {
        var app = new FakeFanControlApp { Backends = [new BackendStatus("fake", BackendProbe.Supported("Found."))] };
        gateway = new BackgroundGateway(app, new ClientActivity(), errors) { ListeningPipeName = pipeName };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await gateway.StartAsync(Token);

    public async ValueTask DisposeAsync()
    {
        await gateway.StopAsync(CancellationToken.None).WaitAsync(Patience, CancellationToken.None);
        gateway.Dispose();
    }

    [Fact]
    public async Task AnswersOneRequestAfterAnother()
    {
        for (var request = 0; request < 5; request++)
            await AssertAnswersAsync();
    }

    [Fact]
    public async Task GivesAClientThatIsSlowToReadItsWholeAnswerWithoutHoldingUpTheNext()
    {
        await using var slow = CreateClient();
        await slow.ConnectAsync(Token);
        await protocol.WriteAsync(slow, new HelloMessage(StreamProtocol.Version), Token);
        await protocol.WriteAsync(slow, new RequestSnapshotMessage(), Token);

        await AssertAnswersAsync(); // the gateway is done with the slow client, which hasn't read anything yet

        Assert.IsType<HelloMessage>(await ReadAsync(slow));
        AssertComplete(await ReadAsync(slow));
    }

    [Fact]
    public async Task AnswersAfterAClientThatHungUpWithoutARequest()
    {
        await using (var client = CreateClient())
            await client.ConnectAsync(Token);

        await AssertAnswersAsync();
    }

    [Fact]
    public async Task AnswersAfterAClientThatSentGarbage()
    {
        await using var client = CreateClient();
        await client.ConnectAsync(Token);
        await client.WriteAsync(new byte[] { 0xFF }, Token);

        await AssertAnswersAsync();
    }

    [Fact]
    public async Task SaysHelloToAClientOnAnotherVersionAndAnswersTheNext()
    {
        await using var client = CreateClient();
        await client.ConnectAsync(Token);
        await protocol.WriteAsync(client, new HelloMessage(StreamProtocol.Version + 1), Token);

        await AssertAnswersAsync(); // the gateway is done with the first client, which hasn't read its hello yet

        Assert.Equal(new HelloMessage(StreamProtocol.Version), await ReadAsync(client));
    }

    [Fact]
    public async Task WaitsForItsNameWhileAnotherProcessHoldsIt()
    {
        await gateway.StopAsync(Token);

        await using (new NamedPipeServerStream(pipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1))
        {
            await gateway.StartAsync(Token);
            await errors.First.WaitAsync(Patience, Token);
            await Task.Delay(200, Token); // enough for a loop that doesn't wait to fail hundreds of times
        }

        Assert.InRange(errors.Count, 1, 5);
        await AssertAnswersAsync();
    }

    [Fact]
    public async Task LetsUsersTalkAndOnlySystemAndAdministratorsControlThePipe()
    {
        await using var client = CreateClient();
        await client.ConnectAsync(Token);

        var rules = client.GetAccessControl().GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .Select(rule => (rule.IdentityReference, rule.PipeAccessRights, rule.AccessControlType));

        Assert.Equal(
            new[]
            {
                (Sid(WellKnownSidType.AuthenticatedUserSid), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow),
                (Sid(WellKnownSidType.LocalSystemSid), PipeAccessRights.FullControl, AccessControlType.Allow),
                (Sid(WellKnownSidType.BuiltinAdministratorsSid), PipeAccessRights.FullControl, AccessControlType.Allow),
            }.ToHashSet(),
            rules.ToHashSet());

        static IdentityReference Sid(WellKnownSidType type) => new SecurityIdentifier(type, null);
    }

    /// <summary>Asks for a snapshot as a client does, and expects all of it.</summary>
    private async Task AssertAnswersAsync()
    {
        var answer = await WithinPatienceAsync(async () =>
        {
            await using var client = CreateClient();
            await client.ConnectAsync(Token);
            return await protocol.RequestAsync(client, new RequestSnapshotMessage(), Token);
        });

        AssertComplete(answer);
    }

    private static void AssertComplete(IMessage answer)
    {
        var snapshot = Assert.IsType<CurrentSnapshotMessage>(answer);
        Assert.Equal([new CurrentSnapshotMessage.BackendDto("fake", ProbeResultDto.Supported, "Found.")], snapshot.Backends);
    }

    private Task<IMessage> ReadAsync(Stream client) => WithinPatienceAsync(() => protocol.ReadAsync(client));

    /// <summary>The protocol blocks while it waits for the gateway, so a test that waits too goes on without it.</summary>
    private static Task<IMessage> WithinPatienceAsync(Func<Task<IMessage>> talk) => Task.Run(talk, Token).WaitAsync(Patience, Token);

    private NamedPipeClientStream CreateClient() => new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

    /// <summary>Counts the errors the gateway logs.</summary>
    private sealed class ErrorCounter : ILogger<BackgroundGateway>
    {
        private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int count;

        public Task First => first.Task;

        public int Count => Volatile.Read(ref count);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            Interlocked.Increment(ref count);
            first.TrySetResult();
        }
    }
}
