using FanControl.App.Control;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.Control;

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
        var strategy = new FirmwareCurveStrategy(fan, Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])));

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
        var strategy = new FirmwareCurveStrategy(fan, Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])));

        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);
        await fan.ReleaseAsync(TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(30, TestContext.Current.CancellationToken);

        Assert.Equal(2, uploads.Count);
    }

    [Fact]
    public async Task ApplyAsync_IgnoresTheTarget()
    {
        var uploads = new List<FirmwareCurveTable>();
        var strategy = new FirmwareCurveStrategy(Fan(uploads), Shape.Resample(new FanCurve("curve", new TemperatureSensor("sensor"), [], [(40f, 20), (80f, 100)])));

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

        await new FirmwareCurveStrategy(fan, first).ApplyAsync(0, TestContext.Current.CancellationToken);
        await new FirmwareCurveStrategy(fan, second).ApplyAsync(0, TestContext.Current.CancellationToken);
        await new FirmwareCurveStrategy(fan, first).ApplyAsync(0, TestContext.Current.CancellationToken);
        await new FirmwareCurveStrategy(fan, first).ApplyAsync(0, TestContext.Current.CancellationToken);

        Assert.Equal([first, second, first], uploads);
    }
}
