using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Ipc;
using TinyFanControl.Service.Updates;
using TinyFanControl.Update.Tests;
using Xunit;

namespace TinyFanControl.Service.Tests;

/// <summary>Drives a real gateway over a real pipe, whose name no other test or service uses.</summary>
[SupportedOSPlatform("windows")]
public sealed class BackgroundGatewayTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly string pipeName = $"tinyfancontrol-tests-{Guid.NewGuid():N}";
    private readonly StreamProtocol protocol = new();
    private readonly ErrorCounter errors = new();
    private readonly FakeTinyFanControlApp app = new() { Backends = [new BackendStatus("fake", BackendProbe.Supported("Found."))] };
    private readonly IConfiguration configuration;
    private BackgroundGateway gateway;

    public BackgroundGatewayTests()
    {
        configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("TinyFanControl:Backends:lhm:Gpu", "false"), new("Elsewhere:Password", "secret")])
            .Build();
        gateway = CreateGateway();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private BackgroundGateway CreateGateway(UpdateWorker? updater = null) =>
        new(app, new ClientActivity(), configuration, errors, updater) { ListeningPipeName = pipeName };

    public async ValueTask InitializeAsync() => await gateway.StartAsync(Token);

    public async ValueTask DisposeAsync()
    {
        await gateway.StopAsync(CancellationToken.None).WaitAsync(Patience, CancellationToken.None);
        gateway.Dispose();
    }

    private async Task RestartAsync(BackgroundGateway next)
    {
        await DisposeAsync();
        gateway = next;
        await InitializeAsync();
    }

    /// <summary>Serves one client at a time from now on, so that an answer means that it is done with the client before.</summary>
    private Task ServeOneAtATimeAsync() =>
        RestartAsync(new BackgroundGateway(app, new ClientActivity(), configuration, errors) { ListeningPipeName = pipeName, MaxConcurrentClients = 1 });

    [Fact]
    public async Task AnswersOneRequestAfterAnother()
    {
        for (var request = 0; request < 5; request++)
            await AssertAnswersAsync();
    }

    [Fact]
    public async Task GivesAClientThatIsSlowToReadItsWholeAnswerWithoutHoldingUpTheNext()
    {
        await using var slow = await ConnectAsync();
        await protocol.WriteAsync(slow, new HelloMessage(StreamProtocol.Version), Token);
        await protocol.WriteAsync(slow, new RequestSnapshotMessage(), Token);
        await protocol.WriteAsync(slow, new StartHeaderCheckMessage(), Token);

        // The gateway gets to the second request once it has written its first answer, which nobody has read yet.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);
        while (app.HeaderCheckCalls.Count == 0)
            await Task.Delay(10, patience.Token);

        await AssertAnswersAsync();
        Assert.IsType<HelloMessage>(await ReadAsync(slow));
        AssertComplete(await ReadAsync(slow));
    }

    /// <summary>The app's window, <c>list --watch</c> and <c>discover</c> stay connected: they ask again every second or two.</summary>
    [Fact]
    public async Task AnswersANewClientWhileOthersStayConnected()
    {
        using PipeDaemonClient window = Client(), list = Client(), discover = Client();
        foreach (var client in new[] { window, list, discover, window, list, discover })
            AssertComplete(await client.GetSnapshotAsync(Token));
    }

    [Fact]
    public async Task AnswersAfterAClientThatHungUpWithoutARequest()
    {
        await ServeOneAtATimeAsync();
        await using (await ConnectAsync())
        {
        }

        await AssertAnswersAsync();
    }

    [Fact]
    public async Task AnswersTheNextClientOnceOneLeavesButNotOneThatGaveUpBefore()
    {
        await ServeOneAtATimeAsync();
        using var staying = Client();
        await staying.GetSnapshotAsync(Token);
        await using (var impatient = await ConnectAsync())
        {
            await protocol.WriteAsync(impatient, new HelloMessage(StreamProtocol.Version), Token);
            await protocol.WriteAsync(impatient, new StartHeaderCheckMessage(), Token);
        }

        var next = AssertAnswersAsync();
        Assert.False(next.IsCompleted);
        staying.CloseConnection();

        await next;
        Assert.Empty(app.HeaderCheckCalls);
        Assert.Equal(0, errors.Count);
    }

    [Fact]
    public async Task HangsUpOnAClientThatSaysNothing()
    {
        await using var silent = await ConnectAsync();

        await AssertAnswersAsync();

        Assert.Equal(0, await silent.ReadAsync(new byte[1], Token));
    }

    [Fact]
    public async Task HangsUpOnAClientThatStopsInTheMiddleOfItsRequest()
    {
        await ServeOneAtATimeAsync();
        await using var stuck = await ConnectAsync();
        await protocol.WriteAsync(stuck, new HelloMessage(StreamProtocol.Version), Token);
        await stuck.WriteAsync(new[] { (byte)IMessage.IpcMessageType.DeleteFanCurve }, Token);

        await AssertAnswersAsync();
    }

    [Fact]
    public async Task StopsWhileAClientSaysNothing()
    {
        await using var silent = await ConnectAsync();

        await gateway.StopAsync(Token).WaitAsync(Patience, Token);
    }

    [Fact]
    public async Task ClosesItsPipesWhenItStopsBeforeItServedAnyone()
    {
        for (var run = 0; run < 20; run++)
        {
            await gateway.StopAsync(Token).WaitAsync(Patience, Token);

            await using (ServicePipe.Listen(pipeName, maxInstances: 1, firstInstanceOnly: true)) // throws while the gateway has the name
            {
            }

            await gateway.StartAsync(Token);
        }
    }

    [Fact]
    public async Task AnswersAfterAClientThatSentGarbage()
    {
        await ServeOneAtATimeAsync();
        await using var client = await ConnectAsync();
        await client.WriteAsync(Enumerable.Repeat((byte)0xFF, 16).ToArray(), Token);

        await AssertAnswersAsync();
    }

    [Fact]
    public async Task SaysHelloToAClientOnAnotherVersionAndAnswersTheNext()
    {
        await ServeOneAtATimeAsync();
        await using var client = await ConnectAsync();
        await protocol.WriteAsync(client, new HelloMessage(StreamProtocol.Version + 1), Token);

        await AssertAnswersAsync(); // the gateway is done with the first client, which hasn't read its hello yet

        Assert.Equal(new HelloMessage(StreamProtocol.Version), await ReadAsync(client));
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new InvalidOperationException("Fan 'x' was not found."), "Fan 'x' was not found." },
        { new ArgumentException("A fan curve needs a name.", "name"), "A fan curve needs a name." },
        { new IOException("The driver is gone."), "The driver is gone." },
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task TellsAClientWhyItsRequestFailed(Exception failure, string reason)
    {
        app.RequestFailure = failure;

        Assert.Equal(new RequestFailedMessage(reason), await RequestAsync(new SetFanModeMessage("x", FanModeDto.Auto)));

        Assert.Equal(1, errors.Count);
        await AssertAnswersAsync();
    }

    public static TheoryData<IMessage> UpdateRequests => [new CheckForUpdatesMessage(), new InstallUpdateMessage(), new SetUpdateChecksMessage(false)];

    [Theory]
    [MemberData(nameof(UpdateRequests), DisableDiscoveryEnumeration = true)]
    public async Task SaysSoWhenItDoesNotUpdateItself(IMessage request)
    {
        Assert.Equal(new RequestFailedMessage("This version of TinyFanControl doesn't update itself."), await RequestAsync(request));

        Assert.Null(Assert.IsType<CurrentSnapshotMessage>(await RequestAsync(new RequestSnapshotMessage())).Update);
    }

    /// <summary>The engine isn't running here, so it stays at whatever it is asked first.</summary>
    [Theory]
    [MemberData(nameof(UpdateRequests), DisableDiscoveryEnumeration = true)]
    public async Task HandsTheUpdaterWhatAClientAsksForAndTellsHowItGoes(IMessage request)
    {
        using var updater = new UpdateWorker(new FakeUpdates().CreateEngine("1.2.0"));
        await RestartAsync(CreateGateway(updater));

        var update = Assert.IsType<CurrentSnapshotMessage>(await RequestAsync(request)).Update!;

        var (phase, automaticChecks) = request switch
        {
            CheckForUpdatesMessage => (UpdatePhaseDto.Checking, true),
            InstallUpdateMessage => (UpdatePhaseDto.Downloading, true),
            _ => (UpdatePhaseDto.Idle, false),
        };
        Assert.Equal(new UpdateStatusDto(phase, "1.2.0", null, 0, automaticChecks, null, null, null, false), update);
        Assert.Equal(0, app.RefreshCallCount);
    }

    [Fact]
    public async Task ReportsOnItselfAndTheHardware()
    {
        var report = Assert.IsType<DiagnosticsMessage>(await RequestAsync(new RequestDiagnosticsMessage())).Report;

        Assert.Contains("TinyFanControl:Backends:lhm:Gpu = false", report);
        Assert.DoesNotContain("secret", report);
        Assert.Contains("A fake chip.", report);
        Assert.Equal(0, app.RefreshCallCount);
    }

    [Fact]
    public async Task ReportsOnItselfAlthoughTheHardwareFails()
    {
        app.DescribeFailure = new IOException("The driver is gone.");

        var report = Assert.IsType<DiagnosticsMessage>(await RequestAsync(new RequestDiagnosticsMessage())).Report;

        Assert.Contains("TinyFanControl:Backends:lhm:Gpu = false", report);
        Assert.Contains("The driver is gone.", report);
    }

    [Fact]
    public async Task PassesEachDiscoveryRequestOnAndAnswersWithWhatDiscoveryShows()
    {
        var candidate = new Core.Hardware.DiscoveryCandidate(
            0, "Fan control at 0x2F.", "Validated for this model", "Test it.", ["The firmware writes 0x80 to it."], ["Runs the fan."], "Restart if it stays loud.", "The fan responded.");
        app.Discovery = App.DiscoveryStatus.Initial with { State = App.DiscoveryState.Ready, Candidates = [candidate] };

        var answers = new[]
        {
            await RequestAsync(new StartDiscoveryMessage()),
            await RequestAsync(new TestDiscoveryCandidateMessage(0)),
            await RequestAsync(new AcceptDiscoveryCandidateMessage(0)),
            await RequestAsync(new CancelDiscoveryMessage()),
        };

        Assert.Equal(["start", "test 0", "accept 0", "cancel"], app.DiscoveryCalls);
        foreach (var answer in answers)
        {
            AssertComplete(answer);
            var discovery = ((CurrentSnapshotMessage)answer).Discovery!;
            Assert.Equal(DiscoveryStateDto.Ready, discovery.State);
            Assert.Equal("Fan control at 0x2F.", Assert.Single(discovery.Candidates).Summary);
        }
    }

    [Fact]
    public async Task PassesEachHeaderCheckRequestOnAndAnswersWithWhatTheCheckShows()
    {
        app.HeaderCheck = new App.HeaderCheckStatus(
            App.HeaderCheckState.Checking,
            [new App.HeaderCheckResult("sim:fan-4", App.HeaderCheckOutcome.NoSpeedSignal), new App.HeaderCheckResult("sim:fan-5", App.HeaderCheckOutcome.Checking)]);

        var answers = new[]
        {
            await RequestAsync(new StartHeaderCheckMessage()),
            await RequestAsync(new CancelHeaderCheckMessage()),
        };

        Assert.Equal(["start", "cancel"], app.HeaderCheckCalls);
        foreach (var answer in answers)
        {
            AssertComplete(answer);
            var check = ((CurrentSnapshotMessage)answer).HeaderCheck!;
            Assert.Equal(HeaderCheckStateDto.Checking, check.State);
            Assert.Equal(
                [new HeaderCheckFanDto("sim:fan-4", HeaderCheckOutcomeDto.NoSpeedSignal), new HeaderCheckFanDto("sim:fan-5", HeaderCheckOutcomeDto.Checking)],
                check.Fans);
        }
    }

    [Fact]
    public async Task TellsAClientWhereNoDiscoveryCanRun()
    {
        Assert.Null(Assert.IsType<CurrentSnapshotMessage>(await RequestAsync(new RequestSnapshotMessage())).Discovery);

        var answer = await RequestAsync(new StartDiscoveryMessage());

        Assert.Equal(new RequestFailedMessage("This service can't look for fan controls on this machine."), answer);
    }

    [Fact]
    public async Task ReadsEverythingForTheFirstClientAfterNobodyWatched()
    {
        await AssertAnswersAsync();
        await AssertAnswersAsync();

        Assert.Equal(1, app.RefreshCallCount);
    }

    [Fact]
    public async Task ReadsNothingForAClientThatOnlyChangesSomething()
    {
        await RequestAsync(new SetFanModeMessage("x", FanModeDto.Auto));

        Assert.Equal(0, app.RefreshCallCount);
    }

    [Fact]
    public async Task AnswersAlthoughACurveFails()
    {
        app.CurvesFail = true;

        await AssertAnswersAsync();

        Assert.Equal(1, app.RefreshCallCount);
    }

    [Fact]
    public async Task WaitsForItsNameWhileAnotherProcessHoldsIt()
    {
        await gateway.StopAsync(Token);

        // It lets others listen on its pipe, where the gateway's access rules wouldn't apply.
        await using (new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances))
        {
            await gateway.StartAsync(Token);
            await errors.First.WaitAsync(Patience, Token);
            await Task.Delay(200, Token); // enough for a loop that doesn't wait to fail hundreds of times
        }

        Assert.InRange(errors.Count, 1, 5);
        await AssertAnswersAsync();
    }

    [Fact]
    public async Task AClientRefusesAPipeOfAnAccountThatDoesNotRunTheService()
    {
        var anotherAccount = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ServicePipe.ConnectAsync(pipeName, [anotherAccount], Token));
    }

    [Fact]
    public async Task LetsLocalUsersTalkAndOnlySystemAndAdministratorsControlThePipe()
    {
        await using var client = await ConnectAsync();
        using var user = WindowsIdentity.GetCurrent();

        Assert.Equal(Environment.IsPrivilegedProcess ? InstalledRules : [.. InstalledRules, RuleOfDeveloper(user.User!)], RulesOf(client.GetAccessControl()));
        Assert.Equal(InstalledRules, RulesOf(ServicePipe.CreateServerSecurity(developer: null)));
    }

    private static (IdentityReference, PipeAccessRights, AccessControlType) RuleOfDeveloper(SecurityIdentifier user) =>
        (user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow);

    private static HashSet<(IdentityReference, PipeAccessRights, AccessControlType)> InstalledRules =>
    [
        (Sid(WellKnownSidType.NetworkSid), PipeAccessRights.FullControl, AccessControlType.Deny),
        (Sid(WellKnownSidType.AuthenticatedUserSid), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow),
        (Sid(WellKnownSidType.LocalSystemSid), PipeAccessRights.FullControl, AccessControlType.Allow),
        (Sid(WellKnownSidType.BuiltinAdministratorsSid), PipeAccessRights.FullControl, AccessControlType.Allow),
    ];

    private static SecurityIdentifier Sid(WellKnownSidType type) => new(type, null);

    private static HashSet<(IdentityReference, PipeAccessRights, AccessControlType)> RulesOf(PipeSecurity security) =>
        security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .Select(rule => (rule.IdentityReference, rule.PipeAccessRights, rule.AccessControlType))
            .ToHashSet();

    /// <summary>Asks for a snapshot as a client does, and expects all of it.</summary>
    private async Task AssertAnswersAsync() => AssertComplete(await RequestAsync(new RequestSnapshotMessage()));

    private Task<IMessage> RequestAsync(IMessage request)
    {
        return ConnectAndRequestAsync().WaitAsync(Patience, Token);

        async Task<IMessage> ConnectAndRequestAsync()
        {
            await using var client = await ConnectAsync();
            return await protocol.RequestAsync(client, request, Token);
        }
    }

    private static void AssertComplete(IMessage answer)
    {
        var snapshot = Assert.IsType<CurrentSnapshotMessage>(answer);
        Assert.Equal([new CurrentSnapshotMessage.BackendDto("fake", ProbeResultDto.Supported, "Found.")], snapshot.Backends);
    }

    private Task<IMessage> ReadAsync(Stream client) => protocol.ReadAsync(client, Token).WaitAsync(Patience, Token);

    private PipeDaemonClient Client() => new() { PipeName = pipeName };

    /// <summary>Connects as the app does.</summary>
    private Task<NamedPipeClientStream> ConnectAsync() => ServicePipe.ConnectAsync(pipeName, Token);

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
