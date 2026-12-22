using TinyFanControl.App.Control;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests.Control;

public sealed class FirmwareCurveStrategyTests
{
    private static readonly FirmwareCurveShape Shape = new([40f, 50f, 60f, 70f, 80f]);

    private static FirmwareCurveController Fan(List<FirmwareCurveTable> uploads) => new("c", Shape)
    {
        UploadHandler = (table, _) => { uploads.Add(table); return Task.CompletedTask; },
    };

    [Fact]
    public async Task ApplyAsync_UploadsTheTableOnce()
    {
        var uploads = new List<FirmwareCurveTable>();
        var fan = Fan(uploads);
        var strategy = new FirmwareCurveStrategy(fan, Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])), new ManualTime());

        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(70, TestContext.Current.CancellationToken);

        Assert.Single(uploads);
        Assert.Equal(strategy.Table, fan.UploadedTable);
    }

    [Fact]
    public async Task ApplyAsync_UploadsAgainAfterARelease()
    {
        var uploads = new List<FirmwareCurveTable>();
        var fan = new FirmwareCurveController("c", Shape)
        {
            UploadHandler = (table, _) => { uploads.Add(table); return Task.CompletedTask; },
            ReleaseHandler = _ => Task.CompletedTask,
        };
        var strategy = new FirmwareCurveStrategy(fan, Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])), new ManualTime());

        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        await fan.ReleaseAsync(TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);

        Assert.Equal(2, uploads.Count);
    }

    /// <summary>Firmware drops a table without saying so, e.g. when the thermal profile changes.</summary>
    [Fact]
    public async Task ApplyAsync_UploadsAgainOnceTheTableIsOld()
    {
        var uploads = new List<FirmwareCurveTable>();
        var time = new ManualTime();
        var strategy = new FirmwareCurveStrategy(Fan(uploads), Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])), time);

        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        time.Advance(FirmwareCurveStrategy.RefreshInterval - TimeSpan.FromSeconds(4));
        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        Assert.Single(uploads);

        time.Advance(TimeSpan.FromSeconds(4));
        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        Assert.Equal(2, uploads.Count);
    }

    [Fact]
    public async Task TimeUntilDue_CountsToTheNextUpload()
    {
        var time = new ManualTime();
        var fan = new FirmwareCurveController("c", Shape) { UploadHandler = (_, _) => Task.CompletedTask, ReleaseHandler = _ => Task.CompletedTask };
        var strategy = new FirmwareCurveStrategy(fan, Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])), time);
        Assert.Equal(TimeSpan.Zero, strategy.TimeUntilDue); // not uploaded yet

        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(FirmwareCurveStrategy.RefreshInterval - TimeSpan.FromSeconds(10), strategy.TimeUntilDue);

        // Another curve's tick shortly before takes it along.
        time.Advance(FirmwareCurveStrategy.RefreshInterval - TimeSpan.FromSeconds(12));
        Assert.Equal(TimeSpan.Zero, strategy.TimeUntilDue);

        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        await fan.ReleaseAsync(TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.Zero, strategy.TimeUntilDue);
    }

    [Fact]
    public async Task ApplyAsync_IgnoresTheTarget()
    {
        var uploads = new List<FirmwareCurveTable>();
        var strategy = new FirmwareCurveStrategy(Fan(uploads), Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])), new ManualTime());

        await strategy.ApplyAsync(0, TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(100, TestContext.Current.CancellationToken);

        Assert.Single(uploads);
    }

    [Fact]
    public async Task ApplyAsync_UploadsWhenTheTableDiffers()
    {
        var uploads = new List<FirmwareCurveTable>();
        var fan = Fan(uploads);
        var first = Shape.Resample(new FanCurve("first", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)]));
        var second = Shape.Resample(new FanCurve("second", new TemperatureSensor("sensor"), [], [(40f, 60), (80f, 100)]));

        await new FirmwareCurveStrategy(fan, first, new ManualTime()).ApplyAsync(0, TestContext.Current.CancellationToken);
        await new FirmwareCurveStrategy(fan, second, new ManualTime()).ApplyAsync(0, TestContext.Current.CancellationToken);
        await new FirmwareCurveStrategy(fan, first, new ManualTime()).ApplyAsync(0, TestContext.Current.CancellationToken);
        await new FirmwareCurveStrategy(fan, first, new ManualTime()).ApplyAsync(0, TestContext.Current.CancellationToken);

        Assert.Equal([first, second, first], uploads);
    }
}
