using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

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

    [Theory]
    [InlineData(0f)]
    [InlineData(-55f)]
    [InlineData(127f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public async Task Refresh_TakesATemperatureThatCannotBeTrueForNoReading(float temperature)
    {
        var reading = 42f;
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(reading) };
        await sensor.Refresh(TestContext.Current.CancellationToken);

        reading = temperature;
        await sensor.Refresh(TestContext.Current.CancellationToken);

        Assert.Null(sensor.CurrentTemperature);
    }
}
