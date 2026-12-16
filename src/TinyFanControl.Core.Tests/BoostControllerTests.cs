using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

public sealed class BoostControllerTests
{
    [Theory]
    [InlineData(0f)]
    [InlineData(-5f)]
    [InlineData(101f)]
    [InlineData(float.NaN)]
    public void Constructor_ThrowsWhenTheMaximumIsOutOfRange(float maxBoostPercent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoostController("boost-1", maxBoostPercent));
    }

    [Theory]
    [InlineData(-3f, 0f)]
    [InlineData(30f, 30f)]
    [InlineData(90f, 60f)]
    public void Snap_ClampsToZeroAndTheMaximum(float percent, float expected)
    {
        var controller = new BoostController("boost-1", 60f);

        Assert.Equal(expected, controller.Snap(percent));
    }

    [Fact]
    public async Task SetBoostAsync_ThrowsUntilAcquired()
    {
        var handlerCalls = 0;
        var controller = new BoostController("boost-1", 60f)
        {
            SetBoostHandler = (_, _) =>
            {
                handlerCalls++;
                return Task.CompletedTask;
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetBoostAsync(25f, TestContext.Current.CancellationToken));

        Assert.Equal(0, handlerCalls);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(61f)]
    [InlineData(float.NaN)]
    public async Task SetBoostAsync_ThrowsOutsideTheRange(float percent)
    {
        var controller = new BoostController("boost-1", 60f)
        {
            SetBoostHandler = (_, _) => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.SetBoostAsync(percent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SetBoostAsync_WritesAndRemembersTheBoost()
    {
        float? writtenBoost = null;
        var controller = new BoostController("boost-1", 60f)
        {
            SetBoostHandler = (percent, _) =>
            {
                writtenBoost = percent;
                return Task.CompletedTask;
            }
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await controller.SetBoostAsync(25f, TestContext.Current.CancellationToken);

        Assert.Equal(25f, writtenBoost);
        Assert.Equal(25f, controller.Boost);
    }

    [Fact]
    public async Task ReleaseAsync_ForgetsTheBoost()
    {
        var controller = new BoostController("boost-1", 60f)
        {
            SetBoostHandler = (_, _) => Task.CompletedTask,
            ReleaseHandler = _ => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);
        await controller.SetBoostAsync(25f, TestContext.Current.CancellationToken);

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Null(controller.Boost);
    }

    [Fact]
    public async Task ReleaseAsync_DrivesToTheMaximumBoostWhenTheHardwareHasNoAutomaticMode()
    {
        float? writtenBoost = null;
        var controller = new BoostController("boost-1", 60f)
        {
            SetBoostHandler = (percent, _) =>
            {
                writtenBoost = percent;
                return Task.CompletedTask;
            }
        };

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(60f, writtenBoost);
    }
}
