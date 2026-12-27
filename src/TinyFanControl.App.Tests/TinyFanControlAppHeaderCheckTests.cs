using TinyFanControl.App.Hardware;
using TinyFanControl.App.Tests.Control;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Persistence;
using Xunit;
using static TinyFanControl.App.Tests.Eventually;

namespace TinyFanControl.App.Tests;

public sealed class TinyFanControlAppHeaderCheckTests : IDisposable
{
    private readonly string stateDirectory = Directory.CreateTempSubdirectory("tinyfancontrol-tests-").FullName;
    private readonly SimulatedSensor cpu = new("cpu", 40f);
    private readonly SimulatedFan turning = new("turning") { Rpm = 900f };
    private readonly SimulatedFan stopped = new("stopped") { Rpm = 0f };
    private readonly SimulatedFan empty = new("empty") { Rpm = 0f };
    private readonly SimulatedFan pump = new("pump") { Control = SimulatedControl.None, Rpm = 0f };
    private readonly SimulatedBackend machine;
    private readonly ManualTime time = new();

    public TinyFanControlAppHeaderCheckTests() => machine = new SimulatedBackend([cpu], [turning, stopped, empty, pump]);

    private string StatePath => Path.Combine(stateDirectory, "tinyfancontrol-state.json");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(stateDirectory, recursive: true);

    [Fact]
    public async Task StartHeaderCheckAsync_ChecksOnlyTheFansThatCanBeDrivenAndReadNoSpeed()
    {
        using var app = await StartAsync();

        await app.StartHeaderCheckAsync(Token);

        Assert.Equal(HeaderCheckState.Checking, app.HeaderCheck.State);
        Assert.Equal(["sim:stopped", "sim:empty"], app.HeaderCheck.Fans.Select(fan => fan.FanId));
        await app.CancelHeaderCheckAsync(Token);
    }

    [Fact]
    public async Task StartHeaderCheckAsync_IsDoneAtOnceWhenEveryFanTurns()
    {
        stopped.Rpm = 700f;
        empty.Rpm = 700f;
        using var app = await StartAsync();

        await app.StartHeaderCheckAsync(Token);

        Assert.Equal(HeaderCheckState.Done, app.HeaderCheck.State);
        Assert.Empty(app.HeaderCheck.Fans);
    }

    [Fact]
    public async Task HeaderCheck_TellsAFanThatSpinsUpFromAHeaderWithNoSpeed()
    {
        using var app = await StartAsync();
        await app.StartHeaderCheckAsync(Token);

        // The stopped fan spins up once driven; the empty header goes on reading 0 RPM.
        await UntilAsync(() => stopped.Percent is 100f);
        stopped.Rpm = 1200f;
        await FinishAsync(app);

        Assert.Equal(
            [new HeaderCheckResult("sim:stopped", HeaderCheckOutcome.Spins), new HeaderCheckResult("sim:empty", HeaderCheckOutcome.NoSpeedSignal)],
            app.HeaderCheck.Fans);
    }

    [Fact]
    public async Task HeaderCheck_GoesOnAfterAHeaderThatFails()
    {
        using var app = await StartAsync();
        app.Fans.Single(fan => fan.Id == "sim:stopped").RefreshHandler =
            _ => stopped.IsAuto ? ValueTask.FromResult<float?>(0f) : throw new IOException("The chip didn't answer.");

        await app.StartHeaderCheckAsync(Token);
        await FinishAsync(app);

        Assert.Equal(
            [new HeaderCheckResult("sim:stopped", HeaderCheckOutcome.NotChecked), new HeaderCheckResult("sim:empty", HeaderCheckOutcome.NoSpeedSignal)],
            app.HeaderCheck.Fans);
        Assert.True(stopped.IsAuto);
    }

    [Fact]
    public async Task HeaderCheck_HandsEachFanBackToItsCurve()
    {
        using var app = await StartAsync();
        await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Curve", "sim:cpu", ["sim:stopped"], [(20f, 30), (60f, 90)]), Token);
        await app.ApplyCurvesAsync(Token);
        var curveDuty = stopped.Percent;

        await app.StartHeaderCheckAsync(Token);
        await UntilAsync(() => stopped.Percent is 100f);

        // While checked, the curve leaves the fan at full speed.
        time.Advance(TimeSpan.FromMilliseconds(FanCurve.MinimumProbeIntervalMs));
        await app.ApplyCurvesAsync(Token);
        Assert.Equal(100f, stopped.Percent);

        await FinishAsync(app);
        Assert.Null(app.IdentifiedFanId);
        Assert.True(empty.IsAuto);

        time.Advance(TimeSpan.FromMilliseconds(FanCurve.MinimumProbeIntervalMs));
        await app.ApplyCurvesAsync(Token);
        Assert.Equal(curveDuty, stopped.Percent);
    }

    [Fact]
    public async Task CancelHeaderCheckAsync_StopsTheCheckAndHandsTheFanBack()
    {
        using var app = await StartAsync();
        await app.StartHeaderCheckAsync(Token);
        await UntilAsync(() => stopped.Percent is 100f);

        await app.CancelHeaderCheckAsync(Token);

        Assert.Equal(HeaderCheckState.Done, app.HeaderCheck.State);
        Assert.All(app.HeaderCheck.Fans, fan => Assert.Equal(HeaderCheckOutcome.NotChecked, fan.Outcome));
        Assert.True(stopped.IsAuto);
        Assert.Null(app.IdentifiedFanId);
    }

    [Fact]
    public async Task CancelHeaderCheckAsync_WaitsForACheckQueuedAheadOfIt()
    {
        using var app = await StartAsync();

        // Hold the gate for a reading so the check and its cancellation both arrive before the check can start.
        var reading = new TaskCompletionSource<float?>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Fans.Single(fan => fan.Id == "sim:stopped").RefreshHandler = _ => new ValueTask<float?>(reading.Task);
        var refresh = app.RefreshAsync(Token);
        var check = app.StartHeaderCheckAsync(Token);
        var cancel = app.CancelHeaderCheckAsync(Token);
        reading.SetResult(0f);
        await Task.WhenAll(refresh, check, cancel).WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Equal(HeaderCheckState.Done, app.HeaderCheck.State);
        Assert.All(app.HeaderCheck.Fans, fan => Assert.Equal(HeaderCheckOutcome.NotChecked, fan.Outcome));
        Assert.True(stopped.IsAuto);
    }

    [Fact]
    public async Task HeaderCheck_EndsWhenTheMachineSleeps()
    {
        using var app = await StartAsync();
        await app.StartHeaderCheckAsync(Token);
        await UntilAsync(() => stopped.Percent is 100f);

        await app.SuspendAsync(Token);

        Assert.Equal(HeaderCheckState.Done, app.HeaderCheck.State);
        Assert.True(stopped.IsAuto);
    }

    [Fact]
    public async Task ResumeAsync_TakesTheFansBackWhenTheSleepStillWaitsForTheCheckToEnd()
    {
        using var app = await StartAsync();
        await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Curve", "sim:cpu", ["sim:turning"], [(20f, 30), (60f, 90)]), Token);
        await app.StartHeaderCheckAsync(Token);
        await UntilAsync(() => stopped.Percent is 100f);

        // The machine sleeps in the middle of the check's read, which only ends once it is awake again.
        var reading = new TaskCompletionSource<float?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var isReading = false;
        app.Fans.Single(fan => fan.Id == "sim:stopped").RefreshHandler = _ =>
        {
            Volatile.Write(ref isReading, true);
            return new ValueTask<float?>(reading.Task);
        };
        await UntilAsync(() => time.HasPendingTimers);
        time.Advance(TinyFanControlApp.HeaderCheckReadInterval);
        await UntilAsync(() => Volatile.Read(ref isReading));
        var suspend = app.SuspendAsync(Token);
        var resume = app.ResumeAsync(Token);
        reading.SetResult(0f);
        await Task.WhenAll(suspend, resume).WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Equal(HeaderCheckState.Done, app.HeaderCheck.State);
        Assert.True(stopped.IsAuto);
        Assert.NotNull(turning.Percent);
    }

    [Fact]
    public async Task HeaderCheck_GivesWayToAFanBeingIdentified()
    {
        using var app = await StartAsync();
        await app.StartHeaderCheckAsync(Token);
        await UntilAsync(() => stopped.Percent is 100f);

        // Ending an identification leaves the check's fan alone; identifying one ends the check.
        await app.IdentifyFanAsync(null, Token);
        Assert.Equal(100f, stopped.Percent);
        await app.IdentifyFanAsync("sim:turning", Token);
        await FinishAsync(app);

        Assert.All(app.HeaderCheck.Fans, fan => Assert.Equal(HeaderCheckOutcome.NotChecked, fan.Outcome));
        Assert.True(stopped.IsAuto);
        Assert.Equal("sim:turning", app.IdentifiedFanId);
        Assert.Equal(100f, turning.Percent);
    }

    [Fact]
    public async Task HeaderCheck_DrivesNothingWhileAFanIsBeingIdentified()
    {
        using var app = await StartAsync();
        await app.IdentifyFanAsync("sim:turning", Token);

        await app.StartHeaderCheckAsync(Token);
        await FinishAsync(app);

        Assert.All(app.HeaderCheck.Fans, fan => Assert.Equal(HeaderCheckOutcome.NotChecked, fan.Outcome));
        Assert.True(stopped.IsAuto);
        Assert.Equal("sim:turning", app.IdentifiedFanId);
    }

    [Fact]
    public async Task StartHeaderCheckAsync_RefusesWhileACheckRuns()
    {
        using var app = await StartAsync();
        await app.StartHeaderCheckAsync(Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartHeaderCheckAsync(Token));
        await app.CancelHeaderCheckAsync(Token);
    }

    [Fact]
    public async Task CancelHeaderCheckAsync_DoesNothingWhenNothingRuns()
    {
        using var app = await StartAsync();

        await app.CancelHeaderCheckAsync(Token);

        Assert.Equal(HeaderCheckStatus.Initial, app.HeaderCheck);
    }

    private async Task<TinyFanControlApp> StartAsync()
    {
        var app = new TinyFanControlApp(new HardwareRuntime([machine]), new AppStateStore(StatePath, time: time), time);
        await app.InitAsync(Token);
        return app;
    }

    /// <summary>Moves the clock a read at a time, whenever the check waits for it, until the check is done.</summary>
    private async Task FinishAsync(TinyFanControlApp app)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (app.HeaderCheck.State is not HeaderCheckState.Done)
        {
            Assert.True(DateTime.UtcNow < deadline, "The check didn't end within five seconds.");
            if (time.HasPendingTimers)
                time.Advance(TinyFanControlApp.HeaderCheckReadInterval);
            else
                await Task.Delay(5, Token);
        }
    }
}
