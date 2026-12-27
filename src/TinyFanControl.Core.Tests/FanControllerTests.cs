using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

public sealed class FanControllerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Constructor_ThrowsWithoutAnId(string? id)
    {
        Assert.Throws<ArgumentException>(() => new DutyController(id!));
    }

    [Theory]
    [InlineData(-1f, 100f, 0f)]
    [InlineData(50f, 40f, 0f)]
    [InlineData(0f, 101f, 0f)]
    [InlineData(0f, 100f, -1f)]
    public void Constructor_ThrowsWhenLimitsOrStepAreOutOfRange(float minPercent, float maxPercent, float stepPercent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DutyController("control-1", minPercent, maxPercent, stepPercent));
    }

    [Theory]
    [InlineData(42.4f, 40f)]
    [InlineData(43f, 45f)]
    [InlineData(5f, 20f)]
    [InlineData(95f, 80f)]
    public void Snap_RoundsToTheStepThenClamps(float percent, float expected)
    {
        var controller = new DutyController("control-1", 20f, 80f, 5f);

        Assert.Equal(expected, controller.Snap(percent));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(19.9f)]
    [InlineData(80.1f)]
    public async Task SetDutyAsync_ThrowsWhenDutyIsNotFiniteOrOutsideTheLimits(float percent)
    {
        var controller = new DutyController("control-1", minPercent: 20, maxPercent: 80)
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.SetDutyAsync(percent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SetDutyAsync_ThrowsUntilAcquired()
    {
        var handlerCalls = 0;
        var controller = new DutyController("control-1")
        {
            SetDutyHandler = (_, _) =>
            {
                handlerCalls++;
                return Task.CompletedTask;
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetDutyAsync(30f, TestContext.Current.CancellationToken));

        Assert.Equal(0, handlerCalls);
    }

    [Fact]
    public async Task SetDutyAsync_DelegatesToHandlerWithDutyAndCancellation()
    {
        float? receivedDuty = null;
        CancellationToken receivedToken = default;

        using var cancellationTokenSource = new CancellationTokenSource();
        var controller = new DutyController("control-1")
        {
            SetDutyHandler = (duty, cancellationToken) =>
            {
                receivedDuty = duty;
                receivedToken = cancellationToken;
                return Task.CompletedTask;
            }
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await controller.SetDutyAsync(42.5f, cancellationTokenSource.Token);

        Assert.Equal(42.5f, receivedDuty);
        Assert.Equal(cancellationTokenSource.Token, receivedToken);
    }

    [Fact]
    public async Task SetDutyAsync_ThrowsByDefaultWhenHandlerNotConfigured()
    {
        var controller = new DutyController("control-1");
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetDutyAsync(30f, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReleaseAsync_UsesTheReleaseHandler()
    {
        var released = false;
        float? writtenDuty = null;
        var controller = new DutyController("control-1")
        {
            SetDutyHandler = (duty, _) =>
            {
                writtenDuty = duty;
                return Task.CompletedTask;
            },
            ReleaseHandler = _ =>
            {
                released = true;
                return Task.CompletedTask;
            }
        };

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.True(released);
        Assert.Null(writtenDuty);
    }

    [Fact]
    public async Task ReleaseAsync_DrivesToFullSpeedWhenTheHardwareHasNoAutomaticMode()
    {
        float? writtenDuty = null;
        var controller = new DutyController("control-1")
        {
            SetDutyHandler = (duty, _) =>
            {
                writtenDuty = duty;
                return Task.CompletedTask;
            }
        };

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(100f, writtenDuty);
    }

    [Fact]
    public async Task ReleaseAsync_ForgetsTheDutyAndTheAcquisition()
    {
        var controller = new DutyController("control-1")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask,
            ReleaseHandler = _ => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);
        await controller.SetDutyAsync(30f, TestContext.Current.CancellationToken);

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Null(controller.Duty);
        Assert.False(controller.IsAcquired);
    }

    [Fact]
    public async Task ReleaseAsync_IsOwedAfterAFailureUntilItWorksOrTheFanIsAcquired()
    {
        var token = TestContext.Current.CancellationToken;
        Exception? failure = new IOException("Busy.");
        var controller = new DutyController("control-1")
        {
            ReleaseHandler = _ => failure is null ? Task.CompletedTask : throw failure
        };
        await controller.AcquireAsync(token);

        await Assert.ThrowsAsync<IOException>(() => controller.ReleaseAsync(token));
        Assert.True(controller.IsReleaseOwed);
        Assert.False(controller.IsAcquired);

        await controller.AcquireAsync(token);
        Assert.False(controller.IsReleaseOwed);

        await Assert.ThrowsAsync<IOException>(() => controller.ReleaseAsync(token));
        failure = null;
        await controller.ReleaseAsync(token);
        Assert.False(controller.IsReleaseOwed);
    }
}
