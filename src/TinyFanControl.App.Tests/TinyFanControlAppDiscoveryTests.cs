using TinyFanControl.App.Hardware;
using TinyFanControl.App.Tests.Hardware;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Persistence;
using Xunit;
using static TinyFanControl.App.Tests.Eventually;

namespace TinyFanControl.App.Tests;

public sealed class TinyFanControlAppDiscoveryTests : IDisposable
{
    private static readonly DiscoveryCandidate Control = Candidate(0, "Fan control at 0x2F.");
    private static readonly DiscoveryCandidate Another = Candidate(1, "Fan control at 0x93.");

    private readonly string stateDirectory = Directory.CreateTempSubdirectory("tinyfancontrol-tests-").FullName;
    private readonly SimulatedSensor cpu = new("cpu", 40f);
    private readonly SimulatedFan caseFan = new("case");
    private readonly SimulatedBackend machine;
    private readonly FakeDiscovery discovery = new();

    public TinyFanControlAppDiscoveryTests() => machine = new SimulatedBackend([cpu], [caseFan]);

    private string StatePath => Path.Combine(stateDirectory, "tinyfancontrol-state.json");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(stateDirectory, recursive: true);

    [Fact]
    public async Task Discovery_IsNullAndStartingThrowsWithoutADiscovery()
    {
        using var app = new TinyFanControlApp(new HardwareRuntime([machine]), new AppStateStore(StatePath));
        await app.InitAsync(Token);

        Assert.Null(app.Discovery);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartDiscoveryAsync(Token));
    }

    [Fact]
    public async Task StartDiscoveryAsync_ShowsWhatItFound()
    {
        using var app = await StartAsync(machine);
        Assert.Equal(DiscoveryState.Idle, app.Discovery!.State);

        await app.StartDiscoveryAsync(Token);
        await UntilAsync(() => app.Discovery!.Progress is not null);
        Assert.Equal(DiscoveryState.Discovering, app.Discovery!.State);
        Assert.Equal("Idle", app.Discovery.Progress!.Phase);

        discovery.Search.SetResult(new DiscoveryReport([Control, Another], ["No second fan."]));
        await UntilAsync(() => app.Discovery!.State is DiscoveryState.Ready);

        Assert.Equal([Control, Another], app.Discovery!.Candidates);
        Assert.Equal(["No second fan."], app.Discovery.Notes);
        Assert.Null(app.Discovery.Progress);
    }

    [Fact]
    public async Task TestDiscoveryCandidateAsync_FollowsTheHottestCpuTemperature()
    {
        var hot = new FakeBackend("hot") { SensorKind = HardwareKind.Cpu, SensorTemperature = 71f };
        var cool = new FakeBackend("cool") { SensorKind = HardwareKind.Cpu, SensorTemperature = 45f };
        var board = new FakeBackend("board") { SensorKind = HardwareKind.Motherboard, SensorTemperature = 90f };
        using var app = await StartAsync(hot, cool, board);
        await app.RefreshAsync(Token);
        await DiscoverAsync(app);

        await app.TestDiscoveryCandidateAsync(Control.Index, Token);
        await UntilAsync(() => discovery.References.Count > 0);

        Assert.Equal(71f, Assert.Single(discovery.References));
        await app.CancelDiscoveryAsync(Token);
    }

    [Fact]
    public async Task StartDiscoveryAsync_ThrowsWhileASearchRuns()
    {
        using var app = await StartAsync(machine);
        await app.StartDiscoveryAsync(Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartDiscoveryAsync(Token));

        await app.CancelDiscoveryAsync(Token);
    }

    [Fact]
    public async Task StartDiscoveryAsync_ShowsWhyASearchFailed()
    {
        using var app = await StartAsync(machine);
        await app.StartDiscoveryAsync(Token);

        discovery.Search.SetException(new IOException("The embedded controller doesn't answer."));
        await UntilAsync(() => app.Discovery!.State is DiscoveryState.Failed);

        Assert.Equal("The embedded controller doesn't answer.", app.Discovery!.Error);
        await app.StartDiscoveryAsync(Token); // a failed search can be run again
        await app.CancelDiscoveryAsync(Token);
    }

    [Fact]
    public async Task CancelDiscoveryAsync_StopsASearchAndForgetsIt()
    {
        using var app = await StartAsync(machine);
        await app.StartDiscoveryAsync(Token);
        await UntilAsync(() => app.Discovery!.Progress is not null);

        await app.CancelDiscoveryAsync(Token);

        Assert.Equal(DiscoveryStatus.Initial, app.Discovery);
        Assert.True(discovery.SearchCancelled);
    }

    [Fact]
    public async Task CancelDiscoveryAsync_DoesNothingWhenNothingRuns()
    {
        using var app = await StartAsync(machine);

        await app.CancelDiscoveryAsync(Token);

        Assert.Equal(DiscoveryStatus.Initial, app.Discovery);
    }

    [Theory]
    [InlineData(nameof(TinyFanControlApp.CancelDiscoveryAsync))]
    [InlineData(nameof(TinyFanControlApp.SuspendAsync))]
    [InlineData(nameof(TinyFanControlApp.StopAsync))]
    public async Task StoppingDiscovery_WaitsForATestQueuedAheadOfIt(string operation)
    {
        using var app = await StartAsync(machine);
        await DiscoverAsync(app);

        // Hold the gate for a reading so the test and its cancellation both arrive before the test can start.
        var reading = new TaskCompletionSource<float?>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Fans.Single().RefreshHandler = _ => new ValueTask<float?>(reading.Task);
        var refresh = app.RefreshAsync(Token);
        var test = app.TestDiscoveryCandidateAsync(Control.Index, Token);
        var stop = operation switch
        {
            nameof(TinyFanControlApp.SuspendAsync) => app.SuspendAsync(Token),
            nameof(TinyFanControlApp.StopAsync) => app.StopAsync(Token),
            _ => app.CancelDiscoveryAsync(Token),
        };

        reading.SetResult(1200f);
        await Task.WhenAll(refresh, test, stop).WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.True(discovery.TestCancelled);
        Assert.Equal(DiscoveryState.Ready, app.Discovery!.State);
        Assert.True(caseFan.IsAuto);
    }

    [Fact]
    public async Task TestDiscoveryCandidateAsync_HandsEveryFanBackUntilTheTestEndsThenTheCurvesDriveThemAgain()
    {
        using var app = await StartAsync(machine);
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);
        await DiscoverAsync(app);

        float? percentWhenTested = -1;
        discovery.Testing = () => percentWhenTested = caseFan.Percent;
        await app.TestDiscoveryCandidateAsync(Control.Index, Token);
        await UntilAsync(() => discovery.TestStarted);

        Assert.Null(percentWhenTested);
        Assert.Equal(DiscoveryState.Testing, app.Discovery!.State);
        await app.ApplyCurvesAsync(Token);
        await app.RefreshAsync(Token);
        Assert.Null(caseFan.Percent);

        var outcome = new DiscoveryTestOutcome(Control.Index, Passed: true, "The fan followed.", [new("full", 5000f)], HandedBack: true);
        discovery.Test.SetResult(outcome);
        await UntilAsync(() => app.Discovery!.State is DiscoveryState.Ready);
        await UntilAsync(() => caseFan.Percent is not null);

        Assert.Equal(outcome, app.Discovery!.LastTest);
        Assert.True(app.Discovery.Candidates.Single(candidate => candidate.Index == Control.Index).TestPassed);
        Assert.False(app.Discovery.Candidates.Single(candidate => candidate.Index == Another.Index).TestPassed);
    }

    [Fact]
    public async Task TestDiscoveryCandidateAsync_RefusesWhatTheSearchDidNotFind()
    {
        using var app = await StartAsync(machine);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.TestDiscoveryCandidateAsync(Control.Index, Token));

        await DiscoverAsync(app);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => app.TestDiscoveryCandidateAsync(7, Token));
        Assert.False(discovery.TestStarted);
    }

    [Fact]
    public async Task CancelDiscoveryAsync_StopsATestAndTheCurvesTakeTheFansBack()
    {
        using var app = await StartAsync(machine);
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await DiscoverAsync(app);
        await app.TestDiscoveryCandidateAsync(Control.Index, Token);

        await app.CancelDiscoveryAsync(Token);

        Assert.True(discovery.TestCancelled);
        Assert.Equal(DiscoveryState.Ready, app.Discovery!.State);
        Assert.Equal("The test was cancelled.", app.Discovery.Error);
        Assert.Equal([Control, Another], app.Discovery.Candidates);
        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task IdentifyFanAsync_ThrowsWhileATestRuns()
    {
        using var app = await StartAsync(machine);
        await DiscoverAsync(app);
        await app.TestDiscoveryCandidateAsync(Control.Index, Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.IdentifyFanAsync("sim:case", Token));

        Assert.Null(caseFan.Percent);
        await app.CancelDiscoveryAsync(Token);
    }

    [Fact]
    public async Task SuspendAsync_StopsATestAndNothingDrivesTheFansUntilResume()
    {
        using var app = await StartAsync(machine);
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await DiscoverAsync(app);
        await app.TestDiscoveryCandidateAsync(Control.Index, Token);

        await app.SuspendAsync(Token);

        Assert.True(discovery.TestCancelled);
        Assert.Null(caseFan.Percent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.TestDiscoveryCandidateAsync(Control.Index, Token));

        await app.ResumeAsync(Token);
        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_OpensTheBackendAgainAndTheCurveThatNamesItsFanDrivesIt()
    {
        var vendor = new FakeBackend("vendor");
        using (var first = await StartAsync(vendor))
        {
            await SaveCurveAsync(first, "vendor:sensor", "vendor:fan");
            await first.StopAsync(Token);
        }

        vendor.OpenFailure = new IOException("No profile for this machine.");
        using var app = await StartAsync(vendor, machine);
        Assert.DoesNotContain(app.Fans, fan => fan.Id == "vendor:fan");
        Assert.Empty(app.FanCurves);
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await DiscoverAsync(app);

        discovery.Accepting = () => vendor.OpenFailure = null;
        discovery.BackendId = "vendor";
        var wakes = 0;
        app.WakeRequested += () => wakes++;
        await app.AcceptDiscoveryCandidateAsync(Another.Index, Token);

        Assert.Equal(1, wakes);
        Assert.Equal([Another.Index], discovery.Accepted);
        Assert.Equal(Another.Index, app.Discovery!.AcceptedCandidate);
        Assert.Contains(app.Fans, fan => fan.Id == "vendor:fan");
        Assert.Equal(2, app.FanCurves.Count);

        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(vendor.Session!.Duty);
        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_DoesNotReportAnActiveFanWhenTheBackendFailsToReopen()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor);
        await DiscoverAsync(app);
        discovery.BackendId = "vendor";
        discovery.Accepting = () => vendor.OpenFailure = new IOException("No controller.");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => app.AcceptDiscoveryCandidateAsync(Another.Index, Token));

        Assert.Contains("No controller.", failure.Message);
        Assert.Null(app.Discovery!.AcceptedCandidate);
        Assert.DoesNotContain(app.Fans, fan => fan.Id == "vendor:fan");
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_HandsBackTheFansOfACurveThatLosesItsSensorThenSelectsTheThermalProfileAgain()
    {
        var vendor = new FakeBackend("vendor");
        var other = new FakeBackend("other");
        using var app = await StartAsync(vendor, other);
        await SaveCurveAsync(app, "vendor:sensor", "other:fan");
        await app.ApplyCurvesAsync(Token);
        await app.SetThermalProfileAsync("other:profile/quiet", Token);
        Assert.NotNull(other.Session!.Duty);
        await DiscoverAsync(app);

        discovery.BackendId = "vendor";
        discovery.Accepting = () => vendor.OpenFailure = new IOException("No controller.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.AcceptDiscoveryCandidateAsync(Another.Index, Token));

        Assert.Null(other.Session.Duty);
        Assert.Equal("other:profile/quiet", other.Session.SelectedProfile);
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_AFanItCouldNotHandBackIsTriedAgainUntilItsBackendReopens()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        await SaveCurveAsync(app, "sim:cpu", "vendor:fan");
        await app.ApplyCurvesAsync(Token);
        await DiscoverAsync(app);
        discovery.BackendId = "vendor";
        var first = vendor.Session!;
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<AggregateException>(() => app.SetFanModeAsync("vendor:fan", FanMode.Auto, Token));

        // Its session stays open, so the fan can still be handed back.
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.AcceptDiscoveryCandidateAsync(Another.Index, Token));
        Assert.Equal(0, first.Disposals);
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        vendor.ReleaseFailure = null;
        await app.AcceptDiscoveryCandidateAsync(Another.Index, Token);
        Assert.Equal(1, first.Disposals);
        var releases = first.Releases;
        await app.ApplyCurvesAsync(Token);

        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
        Assert.Null(first.Duty);
        Assert.Equal(releases, first.Releases);
    }

    [Fact]
    public async Task TestDiscoveryCandidateAsync_AFanItCouldNotHandBackIsTriedAgain()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor);
        await DiscoverAsync(app);
        var releases = vendor.Session!.Releases;
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        var woken = false;
        app.WakeRequested += () => woken = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.TestDiscoveryCandidateAsync(Control.Index, Token));

        Assert.True(woken); // the daemon sleeps while no curve drives a fan
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);
        vendor.ReleaseFailure = null;
        await app.ApplyCurvesAsync(Token);
        Assert.Equal(releases + 1, vendor.Session.Releases);
        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_EndsAnIdentification()
    {
        using var app = await StartAsync(machine);
        await DiscoverAsync(app);
        await app.IdentifyFanAsync("sim:case", Token);

        discovery.BackendId = "sim";
        await app.AcceptDiscoveryCandidateAsync(Another.Index, Token);

        Assert.Null(app.IdentifiedFanId);
        Assert.True(caseFan.IsAuto);
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_LeavesTheBackendAloneWhenTheCandidateIsRefused()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor);
        await DiscoverAsync(app);
        discovery.Accepting = () => throw new InvalidOperationException("Its test hasn't passed.");
        discovery.BackendId = "vendor";

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.AcceptDiscoveryCandidateAsync(Control.Index, Token));

        Assert.Equal(1, vendor.Openings);
        Assert.Null(app.Discovery!.AcceptedCandidate);
    }

    [Fact]
    public async Task AcceptDiscoveryCandidateAsync_ThrowsWhileATestRuns()
    {
        using var app = await StartAsync(machine);
        await DiscoverAsync(app);
        await app.TestDiscoveryCandidateAsync(Control.Index, Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.AcceptDiscoveryCandidateAsync(Another.Index, Token));

        await app.CancelDiscoveryAsync(Token);
        Assert.Empty(discovery.Accepted);
    }

    private async Task<TinyFanControlApp> StartAsync(params IHardwareBackend[] backends)
    {
        var app = new TinyFanControlApp(new HardwareRuntime(backends), new AppStateStore(StatePath), discovery: discovery);
        await app.InitAsync(Token);
        return app;
    }

    private static DiscoveryCandidate Candidate(int index, string summary) =>
        new(index, summary, "Validated for this model", "Test it.", ["The firmware writes 0x80 to it."], ["Runs the fan."], "Restart if it stays loud.", "The fan responded.");

    /// <summary>Runs a search that finds <see cref="Control"/> and <see cref="Another"/>.</summary>
    private async Task DiscoverAsync(TinyFanControlApp app)
    {
        discovery.Search.TrySetResult(new DiscoveryReport([Control, Another], []));
        await app.StartDiscoveryAsync(Token);
        await UntilAsync(() => app.Discovery!.State is DiscoveryState.Ready);
    }

    private static Task<FanCurve> SaveCurveAsync(TinyFanControlApp app, string sensorId, string fanId) =>
        app.SaveFanCurveAsync(new FanCurveDefinition(null, "Curve", sensorId, [fanId], [(20f, 30), (60f, 90)]), Token);

    /// <summary>A discovery that finds and tests what a test tells it to, when it tells it to.</summary>
    private sealed class FakeDiscovery : IFanDiscovery
    {
        public TaskCompletionSource<DiscoveryReport> Search { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<DiscoveryTestOutcome> Test { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<float?> References { get; } = [];

        public List<int> Accepted { get; } = [];

        public volatile bool SearchCancelled;

        public volatile bool TestStarted;

        public volatile bool TestCancelled;

        public Action? Testing { get; set; }

        public Action? Accepting { get; set; }

        public string BackendId { get; set; } = "ec";

        public async Task<DiscoveryReport> DiscoverAsync(IProgress<DiscoveryProgress>? progress, CancellationToken cancellationToken)
        {
            progress?.Report(new DiscoveryProgress("Idle", 0.1f, "Watching the idle machine."));
            try
            {
                return await Search.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                SearchCancelled = true;
                throw;
            }
        }

        public async Task<DiscoveryTestOutcome> TestAsync(
            int candidate,
            Func<CancellationToken, ValueTask<float?>> referenceTemperature,
            IProgress<DiscoveryProgress>? progress,
            CancellationToken cancellationToken)
        {
            References.Add(await referenceTemperature(cancellationToken));
            Testing?.Invoke();
            TestStarted = true;
            progress?.Report(new DiscoveryProgress("Test", 0.5f, "Running the fan at full speed."));
            try
            {
                return await Test.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TestCancelled = true;
                throw;
            }
        }

        public string Accept(int candidate)
        {
            Accepting?.Invoke();
            Accepted.Add(candidate);
            return BackendId;
        }
    }
}
