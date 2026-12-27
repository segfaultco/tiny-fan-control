using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App.Tests.Control;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Lhm.Adlx;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

[Collection<MetricsCollection>]
public sealed class RadeonFanTests : IDisposable
{
    private const string PnpString = @"PCI\VEN_1002&DEV_7550&SUBSYS_24261849&REV_C0";
    private const string ControlId = "lhm:/gpu-amd/0/control/0";

    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeHardware gpu = new(HardwareType.GpuAmd, "AMD Radeon RX 9070 XT", "gpu-amd", "0");
    private readonly FakeSensor control;
    private readonly FakeRadeonFan fan = new($@"{PnpString}\4&1A2B3C4D&0&0019");
    private readonly LogRecorder log = new();

    public RadeonFanTests()
    {
        gpu.AddSensor(SensorType.Fan, "fan", 0, 0f);
        control = gpu.AddSensor(SensorType.Control, "control", 0, 0f);
        gpu.AddSensor(SensorType.Temperature, "temperature", 0, 38f);
    }

    public void Dispose() => File.Delete(markPath);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LhmSession Open(bool drive = true, IAdlx? adlx = null) =>
        new([gpu], () => { }, _ => false, new ManualTime(), NullLogger.Instance,
            new RadeonFans(adlx ?? new FakeAdlx(fan), string.Empty, drive, new DrivenMark(markPath), log, hardware => hardware == gpu ? PnpString : null));

    private static async Task<DutyController> Acquired(IHardwareSession session)
    {
        var controller = Assert.IsType<DutyController>(Assert.Single(session.FanControllers));
        await controller.AcquireAsync(Token);
        return controller;
    }

    [Fact]
    public void Open_OffersNoControlForAFanAdlxTunesWhenItMayNotDriveIt()
    {
        using var session = Open(drive: false);

        Assert.Empty(session.FanControllers);
        Assert.Null(Assert.Single(session.Fans).FanController);
        Assert.Contains("only read", session.Describe());
    }

    [Fact]
    public void Open_KeepsLibreHardwareMonitorsControlForAGpuAdlxDoesNotTune()
    {
        using var session = Open(adlx: new FakeAdlx(new FakeRadeonFan(@"PCI\VEN_1002&DEV_73BF"))); // another GPU

        Assert.Equal(ControlId, Assert.Single(session.FanControllers).Id);
        Assert.Equal(ControlId, Assert.Single(session.Fans).FanController?.Id);
    }

    [Fact]
    public void Open_PairsTheFanWithAControllerThatTakesTheCurvesSpeeds()
    {
        fan.SpeedRange = new(20, 100, 5);
        using var session = Open();

        var controller = Assert.IsType<DutyController>(Assert.Single(session.Fans).FanController);
        Assert.Equal(ControlId, controller.Id);
        Assert.Equal((20f, 100f, 5f), (controller.MinPercent, controller.MaxPercent, controller.StepPercent));
        Assert.Equal(0, fan.Writes);
    }

    [Fact]
    public async Task SetDutyAsync_WritesAFlatCurveAtTheDutyAndTurnsZeroRpmOff()
    {
        using var session = Open();
        var controller = await Acquired(session);

        await controller.SetDutyAsync(55, Token);

        Assert.Equal(FakeRadeonFan.UserCurve.Select(point => new FanCurvePoint(point.Temperature, 55)), fan.Curve);
        Assert.False(fan.ZeroRpm);
        Assert.Equal(0, control.Control!.Writes);
        Assert.True(File.Exists(markPath));
    }

    [Fact]
    public async Task ReleaseAsync_GivesBackTheCurveAndZeroRpmItFound()
    {
        using var session = Open();
        var controller = await Acquired(session);
        await controller.SetDutyAsync(55, Token);
        await controller.SetDutyAsync(80, Token);

        await controller.ReleaseAsync(Token);

        Assert.Equal(FakeRadeonFan.UserCurve, fan.Curve);
        Assert.True(fan.ZeroRpm);
        Assert.False(File.Exists(markPath));
    }

    [Fact]
    public async Task ReleaseAsync_WritesNothingToAFanNobodyDrove()
    {
        using var session = Open();

        await FanController.ReleaseAllAsync(session.FanControllers, Token);

        Assert.Equal(0, fan.Writes);
    }

    [Fact]
    public async Task ReleaseAsync_GivesTheDefaultsBackAfterACrash()
    {
        var crashed = Open();
        await (await Acquired(crashed)).SetDutyAsync(80, Token);

        // The process died with the fan driven: the curve it finds is its own flat one.
        using var restarted = Open();
        await FanController.ReleaseAllAsync(restarted.FanControllers, Token);

        Assert.Equal(FakeRadeonFan.DefaultCurve, fan.Curve);
        Assert.True(fan.ZeroRpm);
        Assert.False(File.Exists(markPath));
    }

    [Fact]
    public async Task SetDutyAsync_AfterACrashGivesTheDefaultsBackOnRelease()
    {
        var crashed = Open();
        await (await Acquired(crashed)).SetDutyAsync(80, Token);

        using var restarted = Open();
        var controller = await Acquired(restarted);
        await controller.SetDutyAsync(40, Token);
        await controller.ReleaseAsync(Token);

        Assert.Equal(FakeRadeonFan.DefaultCurve, fan.Curve);
    }

    [Fact]
    public async Task ReleaseAsync_AfterACrashLeavesTheCurveWhenTheDriverHasNoDefaults()
    {
        var crashed = Open();
        await (await Acquired(crashed)).SetDutyAsync(80, Token);
        fan.Defaults = null;
        var writes = fan.Writes;

        using var restarted = Open();
        await FanController.ReleaseAllAsync(restarted.FanControllers, Token);

        Assert.Equal(writes, fan.Writes);
        Assert.Equal([LogLevel.Warning], log.Levels);
        Assert.False(File.Exists(markPath));
    }

    [Fact]
    public async Task ReadBackAsync_GivesTheCurvesSpeedAfterAnUpdateThatReadIt()
    {
        using var session = Open();
        var controller = await Acquired(session);
        await controller.SetDutyAsync(55, Token);

        Assert.Null(await controller.ReadBackAsync(Token));

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { ControlId }), Token);
        Assert.Equal(55f, await controller.ReadBackAsync(Token));

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "lhm:/gpu-amd/0/temperature/0" }), Token);
        Assert.Null(await controller.ReadBackAsync(Token));
    }

    [Fact]
    public async Task ReadBackAsync_GivesTheSpeedFurthestFromTheDutyOfACurveSomeoneElseWrote()
    {
        using var session = Open();
        var controller = await Acquired(session);
        await controller.SetDutyAsync(55, Token);
        fan.Curve = [.. FakeRadeonFan.UserCurve];

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(100f, await controller.ReadBackAsync(Token));
    }

    [Fact]
    public async Task UpdateAsync_AllocatesNothingWhileAFanIsDriven()
    {
        using var session = Open();
        var controller = await Acquired(session);
        await controller.SetDutyAsync(55, Token);
        await session.UpdateAsync(ReadScope.All, Token);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var update = session.UpdateAsync(ReadScope.All, Token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await update;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Dispose_EndsAdlxBeforeLibreHardwareMonitorClosesItsAdl()
    {
        var adlx = new FakeAdlx(fan);
        bool? adlxEndedFirst = null;
        var session = new LhmSession([gpu], () => adlxEndedFirst = adlx.Disposed, _ => false, new ManualTime(), NullLogger.Instance,
            new RadeonFans(adlx, string.Empty, drive: true, new DrivenMark(markPath), log, _ => PnpString));

        session.Dispose();

        Assert.True(adlxEndedFirst);
    }
}
