using System.Diagnostics.Metrics;
using TinyFanControl.App.Control;
using TinyFanControl.App.Hardware;
using TinyFanControl.App.Tests.Control;
using TinyFanControl.App.Tests.Hardware;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.App.Tests;

[Collection<MetricsCollection>]
public sealed class TinyFanControlAppTests : IDisposable
{
    private readonly string stateDirectory = Directory.CreateTempSubdirectory("tinyfancontrol-tests-").FullName;
    private readonly SimulatedSensor cpu = new("cpu", 40f);
    private readonly SimulatedSensor gpu = new("gpu", 40f);
    private readonly SimulatedFan caseFan = new("case");
    private readonly SimulatedFan gpuFan = new("gpu-fan");
    private readonly SimulatedFan dutyFan = new("duty-fan");
    private readonly SimulatedFan levelFan = new("level-fan") { Control = SimulatedControl.Levels };
    private readonly SimulatedFan firmwareFan = new("firmware-fan") { Control = SimulatedControl.FirmwareCurve };
    private readonly SimulatedFan boostFan = new("boost-fan") { Control = SimulatedControl.Boost };
    private readonly SimulatedFan monitorFan = new("monitor-fan") { Control = SimulatedControl.None };
    private readonly SimulatedBackend machine;
    private readonly ManualTime time = new();

    /// <summary>A machine with one fan of every kind and three thermal profiles. It reads the same sensors as <see cref="machine"/>, but its fans are its own.</summary>
    private readonly SimulatedBackend fleet;

    public TinyFanControlAppTests()
    {
        machine = new SimulatedBackend([cpu, gpu], [caseFan, gpuFan]);
        fleet = new SimulatedBackend(
            [cpu, gpu],
            [dutyFan, levelFan, firmwareFan, boostFan, monitorFan],
            ["Quiet", "Balanced", "Performance"])
        {
            ActiveThermalProfile = "Balanced",
        };
    }

    /// <summary>The fleet's fans a curve can drive: every one but the monitor-only fan.</summary>
    private IEnumerable<SimulatedFan> DrivableFleetFans => fleet.Fans.Where(fan => fan.Control is not SimulatedControl.None);

    private string StatePath => Path.Combine(stateDirectory, "tinyfancontrol-state.json");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(stateDirectory, recursive: true);

    [Fact]
    public async Task InitAsync_WorksAfterARequestThatCameTooEarly()
    {
        using var app = CreateApp(machine);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveCurveAsync(app, "sim:cpu", "sim:case"));

        // Operations take turns: a request that is refused has to give its turn back.
        await app.InitAsync(Token).WaitAsync(TimeSpan.FromSeconds(5), Token);

        await SaveCurveAsync(app, "sim:cpu", "sim:case");
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReadsTheHardwareOnceForEveryDueCurve()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan");

        await app.ApplyCurvesAsync(Token);

        Assert.Equal(1, machine.Reads);
        Assert.NotNull(caseFan.Percent);
        Assert.NotNull(gpuFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_LeavesTheHardwareAloneWhileNoCurveIsDue()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 60_000);
        await app.ApplyCurvesAsync(Token);

        await app.ApplyCurvesAsync(Token);

        Assert.Equal(1, machine.Reads);
    }

    [Fact]
    public async Task NextTickDelay_IsTheIntervalOfACurveFasterThanTheDefault()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan", probeIntervalMs: 2_000);
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 1_500);
        Assert.Equal(TimeSpan.FromSeconds(1.5), app.NextTickDelay); // not probed yet

        await app.ApplyCurvesAsync(Token);

        Assert.Equal(TimeSpan.FromSeconds(1.5), app.NextTickDelay);
    }

    [Fact]
    public async Task NextTickDelay_IsTheLongestWhileNoCurveDrivesAFan()
    {
        using var app = await StartAsync();
        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);

        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
    }

    [Fact]
    public async Task NextTickDelay_CountsFromTheLastProbe()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 60_000);
        await app.ApplyCurvesAsync(Token);

        // As when something else wakes the daemon halfway: the rest of the interval is left, not all of it again.
        time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(30), app.NextTickDelay);
    }

    [Fact]
    public async Task NextTickDelay_PicksTheEarliestDueCurveRatherThanTheShortestInterval()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 5_200);
        await app.ApplyCurvesAsync(Token);

        time.Advance(TimeSpan.FromMilliseconds(350));

        // A freshly probed 5 s curve has ~5 s left, while the 5.2 s curve probed earlier has ~4.85 s left.
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan", probeIntervalMs: 5_000);
        await app.ApplyCurvesAsync(Token);

        Assert.Equal(TimeSpan.FromMilliseconds(4_850), app.NextTickDelay);
    }

    /// <summary>The firmware follows its own sensor: a tick would only read one for nobody.</summary>
    [Fact]
    public async Task ApplyCurvesAsync_LeavesACurveTheFirmwareRunsAloneUntilItsNextUpload()
    {
        using var app = await StartAsync(fleet);
        await SaveCurveAsync(app, "sim:cpu", "sim:firmware-fan");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(firmwareFan.Table);
        Assert.Equal(FirmwareCurveStrategy.RefreshInterval, app.NextTickDelay);
        var (reads, writes) = (fleet.Reads, fleet.Writes);

        time.Advance(TimeSpan.FromSeconds(10));
        await app.ApplyCurvesAsync(Token);
        Assert.Equal((reads, writes), (fleet.Reads, fleet.Writes));

        time.Advance(FirmwareCurveStrategy.RefreshInterval - TimeSpan.FromSeconds(10));
        await app.ApplyCurvesAsync(Token);
        Assert.Equal((reads + 1, writes + 1), (fleet.Reads, fleet.Writes));
    }

    [Fact]
    public async Task ApplyCurvesAsync_StillFollowsTheSensorForAFanBesideOneTheFirmwareRuns()
    {
        using var app = await StartAsync(fleet);
        await app.SaveFanCurveAsync(
            new FanCurveDefinition(null, "Curve", "sim:cpu", ["sim:firmware-fan", "sim:duty-fan"], [(20f, 30), (60f, 90)]),
            Token);
        await app.ApplyCurvesAsync(Token);
        var duty = dutyFan.Percent;
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        cpu.Temperature = 70f;
        time.Advance(TimeSpan.FromSeconds(2));
        await app.ApplyCurvesAsync(Token);

        Assert.NotEqual(duty, dutyFan.Percent);
    }

    [Fact]
    public async Task RefreshAsync_ShowsTheTargetOfACurveTheFirmwareRuns()
    {
        using var app = await StartAsync(fleet);
        await SaveCurveAsync(app, "sim:cpu", "sim:firmware-fan");
        await app.ApplyCurvesAsync(Token);
        var target = app.FanCurves.Single().TargetPercentage;

        cpu.Temperature = 70f;
        time.Advance(TimeSpan.FromSeconds(2));
        await app.RefreshAsync(Token);

        Assert.NotEqual(target, app.FanCurves.Single().TargetPercentage);
    }

    [Fact]
    public async Task NextTickDelay_RetriesAFailingCurveTheFirmwareRunsWithoutWaitingForItsUpload()
    {
        using var app = await StartAsync(fleet);
        await SaveCurveAsync(app, "sim:cpu", "sim:firmware-fan");
        await app.ApplyCurvesAsync(Token);

        cpu.Temperature = null;
        time.Advance(FirmwareCurveStrategy.RefreshInterval);
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        Assert.Null(firmwareFan.Table);
        Assert.Equal(TimeSpan.FromMilliseconds(FanCurve.MinimumProbeIntervalMs), app.NextTickDelay);
    }

    [Fact]
    public async Task NextTickDelay_RetriesAFailingLongIntervalCurveAtDefaultPace()
    {
        cpu.Temperature = null;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 60_000);

        // A failing curve resets its timestamp on every tick; waiting 2 s avoids a tight spin loop.
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        cpu.Temperature = 40f;
        await app.ApplyCurvesAsync(Token);
        Assert.InRange(app.NextTickDelay.TotalMilliseconds, 30_000, 60_000);
    }

    [Fact]
    public async Task NextTickDelay_RetriesAnAsleepLongIntervalCurveAtDefaultPace()
    {
        gpu.IsAsleep = true;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:gpu", "sim:case", probeIntervalMs: 60_000);

        // A curve whose sensor is asleep never records a probe; waiting 2 s avoids a tight spin loop.
        await app.ApplyCurvesAsync(Token);
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        await app.ApplyCurvesAsync(Token);
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        gpu.IsAsleep = false;
        await app.ApplyCurvesAsync(Token);
        Assert.InRange(app.NextTickDelay.TotalMilliseconds, 30_000, 60_000);
    }

    [Fact]
    public async Task NextTickDelay_RetriesAtDefaultPaceToHandBackTheFansOfAFailingLongIntervalCurve()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        await SaveCurveAsync(app, "sim:cpu", "vendor:fan", probeIntervalMs: 60_000);
        await app.ApplyCurvesAsync(Token);

        cpu.Temperature = null;
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        time.Advance(TimeSpan.FromSeconds(60));
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));
        Assert.NotNull(vendor.Session!.Duty);
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        vendor.ReleaseFailure = null;
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));
        Assert.Null(vendor.Session.Duty);
    }

    /// <summary>The daemon sleeps until the next tick is due, which may be never.</summary>
    [Fact]
    public async Task WakeRequested_TellsOfWhateverMakesATickDueSooner()
    {
        using var app = await StartAsync();
        var woken = false;
        app.WakeRequested += () => woken = true;

        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        Assert.True(woken);

        woken = false;
        await app.IdentifyFanAsync("sim:gpu-fan", Token);
        Assert.True(woken);

        await app.SuspendAsync(Token);
        woken = false;
        await app.ResumeAsync(Token);
        Assert.True(woken);
    }

    [Fact]
    public async Task ApplyCurvesAsync_LeavesTheHardwareAloneWhenNoCurveDrivesAFan()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

        await app.ApplyCurvesAsync(Token);

        Assert.Equal(0, machine.Reads);
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReadsAFanOnlyWhenItsDutyIsDueACheck()
    {
        // A simulated fan's speed is read with its duty, so it tells which ticks read the fan.
        caseFan.Rpm = 1000f;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        var fan = app.Fans.Single(item => item.Id == "sim:case");

        // The takeover reads only the curve's sensor, the tick after it checks the duty, and the next one doesn't.
        await app.ApplyCurvesAsync(Token);
        await fan.Refresh(Token);
        Assert.Null(fan.CurrentSpeed);

        await NextTickAsync(app);
        await fan.Refresh(Token);
        Assert.Equal(1000f, fan.CurrentSpeed);

        caseFan.Rpm = 1500f;
        await NextTickAsync(app);
        await fan.Refresh(Token);
        Assert.Equal(1000f, fan.CurrentSpeed);
        Assert.Equal(3, machine.Reads);
    }

    [Fact]
    public async Task ApplyCurvesAsync_KeepsWhatEachTickReadForTheCurve()
    {
        caseFan.Rpm = 1000f;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");

        await app.ApplyCurvesAsync(Token);
        cpu.Temperature = 55f;
        caseFan.Rpm = 1200f;
        time.Advance(TimeSpan.FromMilliseconds(ReadingHistory.SlotMs));
        await app.ApplyCurvesAsync(Token);
        cpu.Temperature = 60f;
        time.Advance(TimeSpan.FromMilliseconds(ReadingHistory.SlotMs));
        await app.ApplyCurvesAsync(Token);

        // Only the second tick read the fan, to check its duty: the others leave a gap, not an old speed.
        Assert.Equal([40f, 55f, 60f], app.RecentReadings("sim:cpu")[^3..]);
        Assert.Equal([null, 1200f, null], app.RecentReadings("sim:case")[^3..]);
        Assert.Empty(app.RecentReadings("sim:gpu"));
    }

    [Fact]
    public async Task ApplyCurvesAsync_KeepsTheSpeedOfAFanWhoseControllerHasAnIdOfItsOwn()
    {
        var backend = new FakeBackend("chip") { ControllerId = "chip:control" };
        using var app = await StartAsync(backend);
        await SaveCurveAsync(app, "chip:sensor", "chip:fan");

        for (var tick = 0; tick < 3; tick++)
        {
            await app.ApplyCurvesAsync(Token);
            time.Advance(TimeSpan.FromMilliseconds(ReadingHistory.SlotMs));
        }

        // Every tick reads the chip for the sensor, and its fan along with it. The first one hadn't written a duty yet.
        Assert.Equal([null, 1000f, 1000f], app.RecentReadings("chip:fan")[^3..]);
    }

    [Fact]
    public async Task RefreshAsync_KeepsTheSpeedOfTheCurvesFansEveryTick()
    {
        caseFan.Rpm = 1000f;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");

        foreach (var rpm in new[] { 1000f, 1200f, 1400f })
        {
            caseFan.Rpm = rpm;
            time.Advance(TimeSpan.FromMilliseconds(ReadingHistory.SlotMs));
            await app.RefreshAsync(Token);
        }

        Assert.Equal([1000f, 1200f, 1400f], app.RecentReadings("sim:case")[^3..]);
    }

    [Fact]
    public async Task ApplyCurvesAsync_KeepsTheSpeedARefreshReadInTheSameSlot()
    {
        caseFan.Rpm = 1000f;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        time.Advance(TimeSpan.FromMilliseconds(ReadingHistory.SlotMs));
        await app.RefreshAsync(Token);

        // A curve that ticks faster than a client's refresh runs between two of them, without reading its fan.
        cpu.Temperature = 55f;
        await NextTickAsync(app);

        Assert.Equal(55f, app.RecentReadings("sim:cpu")[^1]);
        Assert.Equal(1000f, app.RecentReadings("sim:case")[^1]);
    }

    [Fact]
    public async Task ApplyCurvesAsync_KeepsDrivingAFanThatKeepsLosingItsDutyAndMarksItDegraded()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        var controller = (DutyController)app.Fans.Single(fan => fan.Id == "sim:case").FanController!;
        cpu.Temperature = 60f;
        caseFan.LostWrites = int.MaxValue;
        await NextTickAsync(app);
        time.Advance(DutyStrategy.CheckInterval);

        await NextTickAsync(app);
        await NextTickAsync(app);

        Assert.Equal(60f, controller.RunningDuty);
        Assert.False(caseFan.IsAuto);

        caseFan.LostWrites = 0;
        time.Advance(DutyStrategy.CheckInterval);
        await NextTickAsync(app);
        Assert.Equal(90f, caseFan.Percent);

        time.Advance(DutyStrategy.CheckInterval);
        await NextTickAsync(app);
        Assert.False(controller.IsDegraded);
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReleasesTheFansOfAFailingCurveAndRunsTheOthers()
    {
        using var app = await StartAsync();
        var curve = await SaveCurveAsync(app, "sim:gpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        // The curve moves to a sensor that gives no reading; another curve keeps working.
        cpu.Temperature = null;
        await SaveCurveAsync(app, "sim:cpu", "sim:case", curve.Id);
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan");

        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        Assert.Null(caseFan.Percent);
        Assert.NotNull(gpuFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_RecordsEachFailingCurve()
    {
        cpu.Temperature = null;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan");
        var recorded = 0L;
        using var listener = new MeterListener();
        listener.SetMeasurementEventCallback<long>((_, count, _, _) => recorded += count);
        listener.EnableMeasurementEvents(TinyFanControlMetrics.CurveFailures);

        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        Assert.Equal(1, recorded);
    }

    [Fact]
    public async Task ApplyCurvesAsync_TakesTheFansBackOnceTheSensorReadsAgain()
    {
        cpu.Temperature = null;
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));

        cpu.Temperature = 40f;
        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);

        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_LeavesTheFansOfASleepingSensorToTheirFirmwareUntilItWakes()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:gpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        PassTheProbeInterval();
        gpu.IsAsleep = true;
        await app.ApplyCurvesAsync(Token);
        Assert.True(caseFan.IsAuto);

        gpu.IsAsleep = false;
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReleasesTheFansOfASleepingSensorEvenIfItsCurveWasJustEdited()
    {
        using var app = await StartAsync();
        var curve = await SaveCurveAsync(app, "sim:gpu", "sim:case");
        await app.ApplyCurvesAsync(Token);

        await SaveCurveAsync(app, "sim:gpu", "sim:case", curve.Id);
        gpu.IsAsleep = true;
        await app.ApplyCurvesAsync(Token);

        Assert.True(caseFan.IsAuto);
    }

    [Fact]
    public async Task ApplyCurvesAsync_ReleasesTheFansOfASleepingSensorOnceAndTriesAgainWhenThatFails()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        await SaveCurveAsync(app, "sim:gpu", "vendor:fan");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(vendor.Session!.Duty);
        var releases = vendor.Session.Releases;
        var curveFailures = 0L;
        using var listener = new MeterListener();
        listener.SetMeasurementEventCallback<long>((_, count, _, _) => curveFailures += count);
        listener.EnableMeasurementEvents(TinyFanControlMetrics.CurveFailures);

        gpu.IsAsleep = true;
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        var failure = await Assert.ThrowsAsync<FanCurvesFailedException>(() => NextTickAsync(app));
        Assert.Same(vendor.ReleaseFailure, Assert.Single(failure.InnerExceptions));

        vendor.ReleaseFailure = null;
        await NextTickAsync(app);
        await NextTickAsync(app);

        Assert.Null(vendor.Session.Duty);
        Assert.Equal(releases + 1, vendor.Session.Releases);
        Assert.Equal(0, curveFailures); // the curve didn't fail, only the release
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("delete")]
    [InlineData("curve loses the fan")]
    public async Task ApplyCurvesAsync_HandsBackAFanNothingDrivesUntilThatWorks(string change)
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        var curve = await SaveCurveAsync(app, "sim:cpu", "vendor:fan");
        await SaveCurveAsync(app, "sim:cpu", "sim:gpu-fan");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(vendor.Session!.Duty);
        var releases = vendor.Session.Releases;

        Task ChangeAsync() => change switch
        {
            "auto" => app.SetFanModeAsync("vendor:fan", FanMode.Auto, Token),
            "delete" => app.DeleteFanCurveAsync(curve.Id, Token),
            _ => SaveCurveAsync(app, "sim:cpu", "sim:case", curve.Id),
        };

        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<AggregateException>(ChangeAsync);

        for (var tick = 0; tick < 3; tick++)
        {
            cpu.Temperature += 5f;
            var before = gpuFan.Percent;
            var failure = await Assert.ThrowsAsync<FanCurvesFailedException>(() => NextTickAsync(app));
            Assert.Same(vendor.ReleaseFailure, Assert.Single(failure.InnerExceptions));
            Assert.NotEqual(before, gpuFan.Percent); // the other curves still run
        }

        Assert.NotNull(vendor.Session.Duty);
        vendor.ReleaseFailure = null;
        await NextTickAsync(app);
        await NextTickAsync(app);

        Assert.Null(vendor.Session.Duty);
        Assert.Equal(releases + 1, vendor.Session.Releases);
        await ChangeAsync();
    }

    [Fact]
    public async Task DeleteFanCurveAsync_AFanItCouldNotHandBackFailsOnlyRequestsAboutThatFan()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        var curve = await SaveCurveAsync(app, "sim:cpu", "vendor:fan");
        await app.ApplyCurvesAsync(Token);
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<AggregateException>(() => app.DeleteFanCurveAsync(curve.Id, Token));

        // Nor do they hold up what they are about: the other fan goes to its curve, and back to its firmware.
        var other = await SaveCurveAsync(app, "sim:cpu", "sim:gpu-fan");
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => NextTickAsync(app));
        Assert.False(gpuFan.IsAuto);
        await app.SetFanModeAsync("sim:gpu-fan", FanMode.Auto, Token);
        Assert.True(gpuFan.IsAuto);
        await app.SetFanModeAsync("sim:gpu-fan", FanMode.Curve, Token);
        await app.DeleteFanCurveAsync(other.Id, Token);

        // Its curve is gone, but a request that names the fan must not say that it worked, however often it is made.
        await Assert.ThrowsAsync<AggregateException>(() => app.SetFanModeAsync("vendor:fan", FanMode.Auto, Token));
        await Assert.ThrowsAsync<AggregateException>(() => app.SetFanModeAsync("vendor:fan", FanMode.Auto, Token));

        vendor.ReleaseFailure = null;
        await app.SetFanModeAsync("vendor:fan", FanMode.Auto, Token);
        Assert.Null(vendor.Session!.Duty);
        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
    }

    [Fact]
    public async Task NextTickDelay_RetriesAtDefaultPaceToHandBackAFanWithNoCurveLeft()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        var curve = await SaveCurveAsync(app, "sim:cpu", "vendor:fan");
        await app.ApplyCurvesAsync(Token);

        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<AggregateException>(() => app.DeleteFanCurveAsync(curve.Id, Token));
        Assert.Equal(TimeSpan.FromSeconds(2), app.NextTickDelay);

        vendor.ReleaseFailure = null;
        await app.ApplyCurvesAsync(Token);
        Assert.Null(vendor.Session!.Duty);
        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyCurvesAsync_LeavesAFanItCouldNotHandBackToWhateverDrivesItSince(bool identified)
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        var curve = await SaveCurveAsync(app, "sim:cpu", "vendor:fan");
        await app.ApplyCurvesAsync(Token);
        var releases = vendor.Session!.Releases;
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<AggregateException>(() => app.DeleteFanCurveAsync(curve.Id, Token));
        vendor.ReleaseFailure = null;

        await (identified ? app.IdentifyFanAsync("vendor:fan", Token) : SaveCurveAsync(app, "sim:cpu", "vendor:fan"));
        await NextTickAsync(app);
        await NextTickAsync(app);

        Assert.NotNull(vendor.Session.Duty);
        Assert.Equal(releases, vendor.Session.Releases);
    }

    [Fact]
    public async Task SuspendAsync_AFanItCouldNotHandBackIsHandedBackAfterTheResume()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        await SaveCurveAsync(app, "sim:gpu", "vendor:fan");
        await app.ApplyCurvesAsync(Token);
        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<AggregateException>(() => app.SuspendAsync(Token));
        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
        await NextTickAsync(app); // tries nothing while the machine sleeps

        // Its curve doesn't take it back either: the sensor is asleep.
        vendor.ReleaseFailure = null;
        gpu.IsAsleep = true;
        await app.ResumeAsync(Token);

        Assert.Null(vendor.Session!.Duty);
    }

    [Fact]
    public async Task StopAsync_ReleasesEveryFanThenSavesTheCurves()
    {
        using (var app = await StartAsync())
        {
            await SaveCurveAsync(app, "sim:cpu", "sim:case");
            await app.ApplyCurvesAsync(Token);

            await app.StopAsync(Token);
        }

        Assert.Null(caseFan.Percent);
        using var restarted = await StartAsync();
        Assert.Equal("sim:case", Assert.Single(Assert.Single(restarted.FanCurves).Fans).Id);
    }

    [Fact]
    public async Task StopAsync_NothingTakesTheFansBackAfterIt()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        await app.StopAsync(Token);

        // Past the curve's probe interval, so a refresh that ran would write the fan.
        PassTheProbeInterval();
        await app.RefreshAsync(Token);
        await app.ApplyCurvesAsync(Token);
        await app.ResumeAsync(Token);

        Assert.Null(caseFan.Percent);
    }

    [Fact]
    public async Task StopAsync_KeepsTheSavedStateWhenTheHardwareNeverOpened()
    {
        await File.WriteAllTextAsync(StatePath, "{ \"schemaVersion\": 2, \"curves\": [] }", Token);
        using var cancellation = new CancellationTokenSource();
        using var app = CreateApp(new FakeBackend("slow") { Opening = cancellation.Cancel });

        await Assert.ThrowsAsync<OperationCanceledException>(() => app.InitAsync(cancellation.Token));
        await app.StopAsync(Token);

        Assert.Equal("{ \"schemaVersion\": 2, \"curves\": [] }", await File.ReadAllTextAsync(StatePath, Token));
    }

    [Fact]
    public async Task Dispose_ClosesTheHardware()
    {
        var vendor = new FakeBackend("vendor");
        var app = await StartAsync(vendor);

        app.Dispose();

        Assert.Equal(1, vendor.Session!.Disposals);
    }

    [Fact]
    public async Task SetFanModeAsync_AutoReleasesTheFanAtOnceAndLaterTicksLeaveItAlone()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

        Assert.Equal(FanMode.Auto, app.GetFanMode("sim:case"));
        Assert.True(caseFan.IsAuto);
        Assert.Null(caseFan.Percent);

        // Past the curve's probe interval, so a curve that still listed the fan would write to it.
        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);

        Assert.True(caseFan.IsAuto);
        Assert.Null(caseFan.Percent);
    }

    [Fact]
    public async Task SetFanModeAsync_CurveAfterAutoDrivesTheFanFromTheNextTick()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

        await app.SetFanModeAsync("sim:case", FanMode.Curve, Token);

        Assert.Equal(FanMode.Curve, app.GetFanMode("sim:case"));
        Assert.True(caseFan.IsAuto);

        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);

        Assert.False(caseFan.IsAuto);
        Assert.NotNull(caseFan.Percent);
    }

    [Theory]
    [InlineData("sim:nope")]
    [InlineData("sim:monitor-fan")]
    public async Task SetFanModeAsync_ThrowsForAnUnknownOrMonitorOnlyFan(string fanId)
    {
        using var app = await StartAsync(fleet);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.SetFanModeAsync(fanId, FanMode.Auto, Token));
    }

    [Fact]
    public async Task SetFanModeAsync_AutoSurvivesARestart()
    {
        using (var app = await StartAsync())
        {
            await SaveCurveAsync(app, "sim:cpu", "sim:case");
            await app.ApplyCurvesAsync(Token);
            await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);
        }

        using var restarted = await StartAsync();
        await restarted.ApplyCurvesAsync(Token);

        Assert.Equal(FanMode.Auto, restarted.GetFanMode("sim:case"));
        Assert.True(caseFan.IsAuto);
        Assert.Null(caseFan.Percent);
    }

    [Fact]
    public async Task SaveFanCurveAsync_DrivesAFanLeftOnAutoOnceItGetsAnotherCurve()
    {
        using var app = await StartAsync();
        var left = await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);
        await app.DeleteFanCurveAsync(left.Id, Token);
        Assert.Equal(FanMode.Curve, app.GetFanMode("sim:case"));

        // Also a fan that was in no curve when it was left on Auto.
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);

        Assert.Equal(FanMode.Curve, app.GetFanMode("sim:case"));
        Assert.Equal(60f, caseFan.Percent);
    }

    [Fact]
    public async Task SaveFanCurveAsync_DrivesAFanLeftOnAutoOnceItMovesToAnotherCurve()
    {
        using (var app = await StartAsync())
        {
            await SaveCurveAsync(app, "sim:cpu", "sim:case");
            var other = await SaveCurveAsync(app, "sim:gpu", "sim:gpu-fan");
            await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

            await SaveCurveAsync(app, "sim:gpu", "sim:case", other.Id);
            await app.ApplyCurvesAsync(Token);

            Assert.Equal(FanMode.Curve, app.GetFanMode("sim:case"));
            Assert.Equal(60f, caseFan.Percent);
        }

        using var restarted = await StartAsync();
        Assert.Equal(FanMode.Curve, restarted.GetFanMode("sim:case"));
    }

    [Fact]
    public async Task DeleteFanCurveAsync_DoesNotGiveAFanBackToACurveWhoseSensorWasMissing()
    {
        using (var app = await StartAsync())
            await SaveCurveAsync(app, "sim:gpu", "sim:case");

        using (var app = await StartAsync(new SimulatedBackend([cpu], [caseFan])))
        {
            var replacement = await SaveCurveAsync(app, "sim:cpu", "sim:case");
            await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);
            await app.DeleteFanCurveAsync(replacement.Id, Token);
        }

        using var restarted = await StartAsync();
        await restarted.ApplyCurvesAsync(Token);
        Assert.True(caseFan.IsAuto);
        Assert.Empty(Assert.Single(restarted.FanCurves).Fans);
    }

    [Fact]
    public async Task SaveFanCurveAsync_KeepsAFanOnAutoWhenItsOwnCurveIsEdited()
    {
        using var app = await StartAsync();
        var curve = await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

        await SaveCurveAsync(app, "sim:gpu", "SIM:CASE", curve.Id);
        await app.ApplyCurvesAsync(Token);

        Assert.Equal(FanMode.Auto, app.GetFanMode("sim:case"));
        Assert.True(caseFan.IsAuto);
    }

    [Fact]
    public async Task SaveFanCurveAsync_EndsAutoOnlyForTheFanThatLeavesItsCurve()
    {
        using var app = await StartAsync(fleet);
        var curve = await app.SaveFanCurveAsync(
            new FanCurveDefinition(null, "Curve", "sim:cpu", ["sim:duty-fan", "sim:level-fan"], [(20f, 30), (60f, 90)]),
            Token);
        var other = await SaveCurveAsync(app, "sim:cpu", "sim:boost-fan");
        await app.SetFanModeAsync("sim:duty-fan", FanMode.Auto, Token);
        await app.SetFanModeAsync("sim:level-fan", FanMode.Auto, Token);
        await app.SetFanModeAsync("sim:boost-fan", FanMode.Auto, Token);

        await SaveCurveAsync(app, "sim:cpu", "sim:level-fan", curve.Id);

        Assert.Equal(FanMode.Curve, app.GetFanMode("sim:duty-fan"));
        Assert.Equal(FanMode.Auto, app.GetFanMode("sim:level-fan"));
        Assert.Equal(FanMode.Auto, app.GetFanMode("sim:boost-fan"));

        await app.DeleteFanCurveAsync(other.Id, Token);

        Assert.Equal(FanMode.Auto, app.GetFanMode("sim:level-fan"));
        Assert.Equal(FanMode.Curve, app.GetFanMode("sim:boost-fan"));
    }

    [Fact]
    public async Task IdentifyFanAsync_RunsEachKindOfFanAtFullSpeedOneAtATime()
    {
        using var app = await StartAsync(fleet);

        await app.IdentifyFanAsync("sim:duty-fan", Token);
        Assert.Equal("sim:duty-fan", app.IdentifiedFanId);
        Assert.Equal(100f, dutyFan.Percent);

        await app.IdentifyFanAsync("sim:level-fan", Token);
        Assert.Equal("sim:level-fan", app.IdentifiedFanId);
        Assert.True(dutyFan.IsAuto);
        Assert.Equal(3, levelFan.Level);

        await app.IdentifyFanAsync("sim:firmware-fan", Token);
        Assert.True(levelFan.IsAuto);
        Assert.All(firmwareFan.Table!.Percentages, percent => Assert.Equal(100, percent));

        await app.IdentifyFanAsync("sim:boost-fan", Token);
        Assert.True(firmwareFan.IsAuto);
        Assert.Equal(50f, boostFan.Percent);

        await app.IdentifyFanAsync(null, Token);
        Assert.Null(app.IdentifiedFanId);
        Assert.All(fleet.Fans, fan => Assert.True(fan.IsAuto));
    }

    [Fact]
    public async Task IdentifyFanAsync_KeepsTheFansCurveOffItUntilItEnds()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotEqual(100f, caseFan.Percent);

        await app.IdentifyFanAsync("sim:case", Token);

        // A tick past the curve's probe interval, and an edit of the curve, leave it at full speed.
        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);
        await SaveCurveAsync(app, "sim:cpu", "sim:case", app.FanCurves.Single().Id);
        await app.RefreshAsync(Token);
        Assert.Equal(100f, caseFan.Percent);

        await app.IdentifyFanAsync(null, Token);
        Assert.True(caseFan.IsAuto);

        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);
        Assert.False(caseFan.IsAuto);
        Assert.NotEqual(100f, caseFan.Percent);
    }

    [Fact]
    public async Task IdentifyFanAsync_EndsByItselfEvenWithNoCurveToApply()
    {
        using var app = await StartAsync();
        await app.IdentifyFanAsync("sim:case", Token);

        time.Advance(TinyFanControlApp.IdentifyLimit - TimeSpan.FromSeconds(1));
        await app.ApplyCurvesAsync(Token);
        Assert.Equal(100f, caseFan.Percent);

        time.Advance(TimeSpan.FromSeconds(1));
        await app.ApplyCurvesAsync(Token);
        Assert.True(caseFan.IsAuto);
        Assert.Null(app.IdentifiedFanId);
    }

    [Fact]
    public async Task IdentifyFanAsync_EndsOnALaterTickWhenTheFanCouldNotBeHandedBack()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor);
        await app.IdentifyFanAsync("vendor:fan", Token);

        vendor.ReleaseFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<IOException>(() => app.IdentifyFanAsync(null, Token));
        var failure = await Assert.ThrowsAsync<FanCurvesFailedException>(() => app.ApplyCurvesAsync(Token));
        Assert.Single(failure.InnerExceptions); // tried once

        vendor.ReleaseFailure = null;
        await app.ApplyCurvesAsync(Token);

        Assert.Null(vendor.Session!.Duty);
        Assert.Null(app.IdentifiedFanId);
        Assert.Equal(TimeSpan.MaxValue, app.NextTickDelay);
    }

    [Fact]
    public async Task IdentifyFanAsync_EndsWhenTheMachineSleeps()
    {
        using var app = await StartAsync();
        await app.IdentifyFanAsync("sim:case", Token);

        await app.SuspendAsync(Token);

        Assert.True(caseFan.IsAuto);
        Assert.Null(app.IdentifiedFanId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.IdentifyFanAsync("sim:case", Token));
        Assert.True(caseFan.IsAuto);
    }

    [Fact]
    public async Task IdentifyFanAsync_EndsWhenTheServiceStops()
    {
        using var app = await StartAsync();
        await app.IdentifyFanAsync("sim:case", Token);

        await app.StopAsync(Token);

        Assert.True(caseFan.IsAuto);
        Assert.Null(app.IdentifiedFanId);
    }

    [Theory]
    [InlineData("sim:nope")]
    [InlineData("sim:monitor-fan")]
    public async Task IdentifyFanAsync_ThrowsForAFanItCannotDriveAndKeepsTheOneItHas(string fanId)
    {
        using var app = await StartAsync(fleet);
        await app.IdentifyFanAsync("sim:duty-fan", Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.IdentifyFanAsync(fanId, Token));

        Assert.Equal("sim:duty-fan", app.IdentifiedFanId);
    }

    [Fact]
    public async Task SetThermalProfileAsync_SwitchesTheFirmwareToThatProfile()
    {
        using var app = await StartAsync(fleet);

        await app.SetThermalProfileAsync("sim:profile/quiet", Token);

        Assert.Equal("Quiet", fleet.ActiveThermalProfile);
    }

    [Fact]
    public async Task SetThermalProfileAsync_ThrowsForAProfileTheFirmwareDoesNotHave()
    {
        using var app = await StartAsync(fleet);

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.SetThermalProfileAsync("sim:profile/turbo", Token));
    }

    [Fact]
    public async Task InitAsync_SelectsTheChosenThermalProfileAgainAfterAFirmwareReset()
    {
        using (var app = await StartAsync(fleet))
        {
            await app.SetThermalProfileAsync("sim:profile/quiet", Token);
        }

        // The firmware falls back to its own choice while the app is not running.
        fleet.ActiveThermalProfile = "Performance";
        using var restarted = await StartAsync(fleet);

        Assert.Equal("Quiet", fleet.ActiveThermalProfile);
    }

    [Fact]
    public async Task SuspendAsync_HandsEveryDrivenFanBackToItsFirmware()
    {
        using var app = await StartAsync(fleet);
        await SaveCurvePerKindAsync(app);
        await app.ApplyCurvesAsync(Token);
        Assert.All(DrivableFleetFans, fan => Assert.False(fan.IsAuto));

        await app.SuspendAsync(Token);

        Assert.All(DrivableFleetFans, fan => Assert.True(fan.IsAuto));
    }

    [Fact]
    public async Task SuspendAsync_TicksNeitherReadNorWriteTheHardwareUntilResume()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        await app.SuspendAsync(Token);
        var reads = machine.Reads;
        var writes = machine.Writes;

        // Past the curve's probe interval, so a tick that ran would read the sensor and write the fan.
        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);
        await app.RefreshAsync(Token);

        Assert.Equal(reads, machine.Reads);
        Assert.Equal(writes, machine.Writes);
    }

    [Fact]
    public async Task ResumeAsync_DrivesTheFansAtOnceEvenWithALongProbeInterval()
    {
        using var app = await StartAsync();
        await SaveCurveAsync(app, "sim:cpu", "sim:case", probeIntervalMs: 60_000);
        await app.ApplyCurvesAsync(Token);
        await app.SuspendAsync(Token);
        Assert.Null(caseFan.Percent);

        await app.ResumeAsync(Token);

        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task ResumeAsync_SelectsTheChosenThermalProfileAgainAfterAFirmwareReset()
    {
        using var app = await StartAsync(fleet);
        await app.SetThermalProfileAsync("sim:profile/quiet", Token);
        await app.SuspendAsync(Token);

        // The firmware falls back to its own choice during the sleep.
        fleet.ActiveThermalProfile = "Performance";
        await app.ResumeAsync(Token);

        Assert.Equal("Quiet", fleet.ActiveThermalProfile);
    }

    [Fact]
    public async Task ResumeAsync_UploadsTheFirmwareTableAgain()
    {
        using var app = await StartAsync(fleet);
        await SaveCurveAsync(app, "sim:cpu", "sim:firmware-fan");
        await app.ApplyCurvesAsync(Token);
        var table = firmwareFan.Table;
        Assert.NotNull(table);
        await app.SuspendAsync(Token);
        Assert.Null(firmwareFan.Table);

        await app.ResumeAsync(Token);

        Assert.Equal(table, firmwareFan.Table);
    }

    [Fact]
    public async Task DeleteFanCurveAsync_HandsTheCurvesFansBackToTheirFirmware()
    {
        using var app = await StartAsync();
        var curve = await SaveCurveAsync(app, "sim:cpu", "sim:case");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        await app.DeleteFanCurveAsync(curve.Id, Token);

        Assert.True(caseFan.IsAuto);
        Assert.Null(caseFan.Percent);
    }

    [Fact]
    public async Task ApplyCurvesAsync_DrivesEachKindOfFanOutOfItsOwnModel()
    {
        cpu.Temperature = 45f;
        using var app = await StartAsync(fleet);
        await SaveCurvePerKindAsync(app);

        await app.ApplyCurvesAsync(Token);

        // The curve gives 67.5 %, and each controller runs what its own model makes of that.
        Assert.Equal(67.5f, dutyFan.Percent);

        // Levels sit at 0, 35, 65 and 100 %, with boundaries halfway between: 67.5 % is past the Low/Medium
        // boundary (50 %) and short of the Medium/High one (82.5 %), so the quantizer picks Medium, index 2.
        Assert.Equal(2, levelFan.Level);

        // The firmware's steps are 30 to 90 °C, ten apart, and the curve is flat from 60 °C.
        Assert.Equal([45, 60, 75, 90, 90, 90, 90], firmwareFan.Table!.Percentages);

        // The most this fan can be boosted by.
        Assert.Equal(50f, boostFan.Percent);
    }

    /// <summary>A tick runs every few seconds for as long as the PC is on, so what it allocates never stops adding up.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tick_AllocatesNothingWhileItDrivesEachKindOfFan(bool watched)
    {
#if DEBUG
        Assert.Skip("In a Debug build every async method allocates: run this with -c Release.");
#endif
        using var app = await StartAsync(fleet);
        await SaveCurvePerKindAsync(app);
        var allocated = 0L;

        // The first minute warms up. The second has everything in it that a tick only does now and then.
        for (var tick = -40; tick < 40; tick++)
        {
            cpu.Temperature = tick % 2 == 0 ? 45f : 70f; // so that every fan gets another speed
            PassTheProbeInterval();

            var before = GC.GetAllocatedBytesForCurrentThread();
            var run = watched ? app.RefreshAsync(Token) : app.ApplyCurvesAsync(Token);
            if (tick >= 0)
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(run.IsCompleted); // on this thread, the only one that is measured
            await run;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public async Task InitAsync_ReleasesEveryKindOfFanAfterACrash()
    {
        var crashed = await StartAsync(fleet);
        await SaveCurvePerKindAsync(crashed);
        await crashed.ApplyCurvesAsync(Token);
        Assert.All(DrivableFleetFans, fan => Assert.False(fan.IsAuto));

        // No StopAsync: the first run crashed.
        using var restarted = await StartAsync(fleet);

        Assert.All(fleet.Fans, fan =>
        {
            Assert.True(fan.IsAuto);
            Assert.Null(fan.Percent);
            Assert.Null(fan.Level);
            Assert.Null(fan.Table);
        });
    }

    [Fact]
    public async Task ApplyCurvesAsync_HandsFansBackWhileTheirSensorsBackendFails()
    {
        var vendor = new FakeBackend("vendor");
        using var app = await StartAsync(vendor, machine);
        await SaveCurveAsync(app, "vendor:sensor", "sim:case");
        await SaveCurveAsync(app, "sim:cpu", "sim:gpu-fan");
        await app.ApplyCurvesAsync(Token);
        Assert.NotNull(caseFan.Percent);

        vendor.UpdateFailure = new IOException("The firmware stopped answering.");
        await Assert.ThrowsAsync<FanCurvesFailedException>(() => NextTickAsync(app));

        Assert.Null(caseFan.Percent);
        Assert.NotNull(gpuFan.Percent);

        vendor.UpdateFailure = null;
        await app.ApplyCurvesAsync(Token);

        Assert.NotNull(caseFan.Percent);
    }

    [Fact]
    public async Task InitAsync_SurvivesAFirmwareThatRefusesTheChosenThermalProfile()
    {
        var vendor = new FakeBackend("vendor");
        using (var app = await StartAsync(vendor))
        {
            await app.SetThermalProfileAsync("vendor:profile/quiet", Token);
            await app.StopAsync(Token);
        }

        vendor.ProfileFailure = new InvalidOperationException("Refused.");
        using var restarted = await StartAsync(vendor);
        await SaveCurveAsync(restarted, "vendor:sensor", "vendor:fan");
        await restarted.ApplyCurvesAsync(Token);

        Assert.NotNull(vendor.Session!.Duty);
    }

    [Fact]
    public async Task StopAsync_KeepsTheCurvesOfABackendThatFailedToOpen()
    {
        var vendor = new FakeBackend("vendor");
        using (var app = await StartAsync(vendor))
        {
            await SaveCurveAsync(app, "vendor:sensor", "vendor:fan");
            await app.StopAsync(Token);
        }

        vendor.OpenFailure = new IOException("No driver.");
        using (var app = await StartAsync(vendor))
        {
            Assert.Empty(app.FanCurves);
            await app.StopAsync(Token);
        }

        vendor.OpenFailure = null;
        using var recovered = await StartAsync(vendor);

        Assert.Equal("vendor:fan", Assert.Single(Assert.Single(recovered.FanCurves).Fans).Id);
    }

    private TinyFanControlApp CreateApp(params IHardwareBackend[] backends) =>
        new(new HardwareRuntime(backends), new AppStateStore(StatePath, time: time), time);

    /// <summary>Starts the app on <paramref name="backends"/>, or on <see cref="machine"/> when there are none.</summary>
    private async Task<TinyFanControlApp> StartAsync(params IHardwareBackend[] backends)
    {
        var app = CreateApp(backends is [] ? [machine] : backends);
        await app.InitAsync(Token);
        return app;
    }

    /// <summary>Moves the clock past the probe interval <see cref="SaveCurveAsync"/> gives a curve, so that it is due.</summary>
    private void PassTheProbeInterval() => time.Advance(TimeSpan.FromMilliseconds(FanCurve.MinimumProbeIntervalMs));

    private async Task NextTickAsync(TinyFanControlApp app)
    {
        PassTheProbeInterval();
        await app.ApplyCurvesAsync(Token);
    }

    private static Task<Core.Models.FanCurve> SaveCurveAsync(
        TinyFanControlApp app,
        string sensorId,
        string fanId,
        Guid? id = null,
        int probeIntervalMs = FanCurve.MinimumProbeIntervalMs) =>
        app.SaveFanCurveAsync(
            new FanCurveDefinition(id, "Curve", sensorId, [fanId], [(20f, 30), (60f, 90)], ProbeIntervalMs: probeIntervalMs),
            Token);

    /// <summary>Gives the fleet's duty, levels, firmware-curve and boost fans a curve each, all reading the CPU.</summary>
    private static async Task SaveCurvePerKindAsync(TinyFanControlApp app)
    {
        foreach (var fanId in (string[])["sim:duty-fan", "sim:level-fan", "sim:firmware-fan", "sim:boost-fan"])
            await SaveCurveAsync(app, "sim:cpu", fanId);
    }
}
