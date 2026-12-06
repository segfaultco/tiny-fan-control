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
            FanController = new DutyController("control-1")
            {
                SetDutyHandler = (_, _) => Task.CompletedTask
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
    public async Task SetDutyAsync_WritesEvenWhenTheRpmReadingEqualsTheRequestedPercentage()
    {
        // The reading is in RPM and the request in percent, so equal numbers say nothing (.issue/010).
        var writeCalls = 0;
        var controller = new DutyController("control-1")
        {
            SetDutyHandler = (_, _) =>
            {
                writeCalls++;
                return Task.CompletedTask;
            }
        };
        var fan = new FanDevice("fan-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(50f),
            FanController = controller
        };

        await controller.AcquireAsync(TestContext.Current.CancellationToken);
        await fan.Refresh(TestContext.Current.CancellationToken);
        await controller.SetDutyAsync(50f, TestContext.Current.CancellationToken);

        Assert.Equal(1, writeCalls);
    }

    [Fact]
    public async Task Refresh_KeepsAMissingReadingMissing()
    {
        var fan = new FanDevice("fan-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(null) };

        await fan.Refresh(TestContext.Current.CancellationToken);

        Assert.Null(fan.CurrentSpeed);
    }
}
