using FanControl.Core.Models;
using Xunit;

namespace FanControl.Core.Tests;

public sealed class FanDeviceTests
{
    [Fact]
    public void Constructor_ThrowsWhenIdIsNull()
    {
        Assert.Throws<ArgumentException>(() => new FanDevice(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Constructor_ThrowsWhenIdIsWhitespace(string id)
    {
        Assert.Throws<ArgumentException>(() => new FanDevice(id));
    }

    [Fact]
    public void IsControllable_ReturnsFalseWhenFanControllerMissing()
    {
        var fan = new FanDevice("fan-1");

        Assert.False(fan.IsControllable);
    }

    [Fact]
    public void IsControllable_ReturnsTrueWhenFanControllerConfigured()
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };

        Assert.True(fan.IsControllable);
    }

    [Fact]
    public async Task Refresh_DoesNothingWhenRefreshHandlerMissing()
    {
        var fan = new FanDevice("fan-1");

        await fan.Refresh(TestContext.Current.CancellationToken);

        Assert.Null(fan.CurrentSpeed);
    }

    [Fact]
    public async Task Refresh_UpdatesCurrentSpeedFromHandler()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        CancellationToken observedToken = default;

        var fan = new FanDevice("fan-1")
        {
            RefreshHandler = cancellationToken =>
            {
                observedToken = cancellationToken;
                return ValueTask.FromResult<float?>(1337f);
            }
        };

        await fan.Refresh(cancellationTokenSource.Token);

        Assert.Equal(1337f, fan.CurrentSpeed);
        Assert.Equal(cancellationTokenSource.Token, observedToken);
    }

    [Fact]
    public async Task UpdateSpeed_ThrowsWhenFanControllerMissing()
    {
        var fan = new FanDevice("fan-1");

        await Assert.ThrowsAsync<InvalidOperationException>(() => fan.UpdateSpeed(40f, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public async Task UpdateSpeed_ThrowsWhenSpeedIsNotFinite(float speed)
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fan.UpdateSpeed(speed, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateSpeed_ThrowsWhenBelowMinimumSpeed()
    {
        var fan = new FanDevice("fan-1")
        {
            MinimumSpeed = 25,
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fan.UpdateSpeed(24.9f, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateSpeed_ThrowsWhenAboveMaximumSpeed()
    {
        var fan = new FanDevice("fan-1")
        {
            MaximumSpeed = 75,
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fan.UpdateSpeed(75.1f, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateSpeed_WritesEvenWhenTheRpmReadingEqualsTheRequestedPercentage()
    {
        // The reading is in RPM and the request in percent, so equal numbers say nothing (.issue/010).
        var updateCalls = 0;
        var fan = new FanDevice("fan-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(50f),
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) =>
                {
                    updateCalls++;
                    return Task.CompletedTask;
                }
            }
        };

        await fan.Refresh(TestContext.Current.CancellationToken);
        await fan.UpdateSpeed(50f, TestContext.Current.CancellationToken);

        Assert.Equal(1, updateCalls);
    }

    [Fact]
    public async Task Refresh_KeepsAMissingReadingMissing()
    {
        var fan = new FanDevice("fan-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(null) };

        await fan.Refresh(TestContext.Current.CancellationToken);

        Assert.Null(fan.CurrentSpeed);
    }

    [Fact]
    public async Task ReleaseAsync_ThrowsWhenNotControllable()
    {
        var fan = new FanDevice("fan-1");

        await Assert.ThrowsAsync<InvalidOperationException>(() => fan.ReleaseAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateSpeed_DelegatesToFanController()
    {
        float? receivedSpeed = null;
        CancellationToken receivedToken = default;

        using var cancellationTokenSource = new CancellationTokenSource();
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (speed, cancellationToken) =>
                {
                    receivedSpeed = speed;
                    receivedToken = cancellationToken;
                    return Task.CompletedTask;
                }
            }
        };

        await fan.UpdateSpeed(61f, cancellationTokenSource.Token);

        Assert.Equal(61f, receivedSpeed);
        Assert.Equal(cancellationTokenSource.Token, receivedToken);
    }
}
