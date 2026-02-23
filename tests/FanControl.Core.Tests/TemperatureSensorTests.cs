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

        await sensor.Refresh();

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
                return Task.FromResult(42.25f);
            }
        };

        await sensor.Refresh(cancellationTokenSource.Token);

        Assert.Equal(42.25f, sensor.CurrentTemperature);
        Assert.Equal(cancellationTokenSource.Token, observedToken);
    }
}
