using FanControl.Core.Models;
using Xunit;

namespace FanControl.Core.Tests;

public sealed class TemperatureSensorTests
{
    [Fact]
    public void Constructor_ThrowsWhenIdIsNull()
    {
        Assert.Throws<ArgumentException>(() => new TemperatureSensor(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Constructor_ThrowsWhenIdIsWhitespace(string id)
    {
        Assert.Throws<ArgumentException>(() => new TemperatureSensor(id));
    }

    [Fact]
    public async Task Refresh_DoesNothingWhenRefreshHandlerMissing()
    {
        var sensor = new TemperatureSensor("sensor-1");

        await sensor.Refresh(TestContext.Current.CancellationToken);

        Assert.Null(sensor.CurrentTemperature);
    }

    [Fact]
    public async Task Refresh_UpdatesCurrentTemperatureFromHandler()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        CancellationToken observedToken = default;

        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = cancellationToken =>
            {
                observedToken = cancellationToken;
                return ValueTask.FromResult<float?>(42.25f);
            }
        };

        await sensor.Refresh(cancellationTokenSource.Token);

        Assert.Equal(42.25f, sensor.CurrentTemperature);
        Assert.Equal(cancellationTokenSource.Token, observedToken);
    }

    [Fact]
    public async Task Refresh_SkipsHandlerWithinProbeInterval()
    {
        var refreshCount = 0;
        var sensor = new TemperatureSensor("sensor-1", probeIntervalMs: 1000)
        {
            RefreshHandler = _ =>
            {
                refreshCount++;
                return ValueTask.FromResult<float?>(40f);
            }
        };

        await sensor.Refresh(TestContext.Current.CancellationToken);
        await sensor.Refresh(TestContext.Current.CancellationToken);

        Assert.Equal(1, refreshCount);
    }

    [Fact]
    public async Task Refresh_RefreshesAgainAfterProbeIntervalElapsed()
    {
        var refreshCount = 0;
        var sensor = new TemperatureSensor("sensor-1", probeIntervalMs: 1)
        {
            RefreshHandler = _ =>
            {
                refreshCount++;
                return ValueTask.FromResult<float?>(40f + refreshCount);
            }
        };

        await sensor.Refresh(TestContext.Current.CancellationToken);
        await Task.Delay(5, TestContext.Current.CancellationToken);
        await sensor.Refresh(TestContext.Current.CancellationToken);

        Assert.Equal(2, refreshCount);
        Assert.Equal(42f, sensor.CurrentTemperature);
    }

    [Fact]
    public async Task Refresh_RefreshesWhenTimerTickLandsSlightlyEarly()
    {
        // A daemon tick with the same period can fire a few ms early (Windows timer granularity).
        var refreshCount = 0;
        var sensor = new TemperatureSensor("sensor-1", probeIntervalMs: 200)
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(40f + ++refreshCount)
        };

        await sensor.Refresh(TestContext.Current.CancellationToken);
        await Task.Delay(185, TestContext.Current.CancellationToken);
        await sensor.Refresh(TestContext.Current.CancellationToken);

        Assert.Equal(2, refreshCount);
    }
}
