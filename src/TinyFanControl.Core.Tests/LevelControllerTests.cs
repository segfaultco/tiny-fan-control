using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

public sealed class LevelControllerTests
{
    private static FanLevel[] ThreeLevels() =>
    [
        new FanLevel("Off", 0f),
        new FanLevel("Low", 40f),
        new FanLevel("High", 100f)
    ];

    [Fact]
    public void Constructor_ThrowsWhenFewerThanTwoLevels()
    {
        Assert.Throws<ArgumentException>(() => new LevelController("level-1", [new FanLevel("Off", 0f)]));
    }

    [Theory]
    [InlineData(40f, 40f)]
    [InlineData(40f, 20f)]
    public void Constructor_ThrowsWhenLevelsAreNotRising(float firstPercent, float secondPercent)
    {
        Assert.Throws<ArgumentException>(() => new LevelController("level-1",
        [
            new FanLevel("Low", firstPercent),
            new FanLevel("High", secondPercent)
        ]));
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(101f)]
    [InlineData(float.NaN)]
    public void Constructor_ThrowsWhenAPercentIsOutOfRange(float percent)
    {
        Assert.Throws<ArgumentException>(() => new LevelController("level-1",
        [
            new FanLevel("Off", percent),
            new FanLevel("High", 100f)
        ]));
    }

    [Fact]
    public async Task SetLevelAsync_ThrowsUntilAcquired()
    {
        var handlerCalls = 0;
        var controller = new LevelController("level-1", ThreeLevels())
        {
            SetLevelHandler = (_, _) =>
            {
                handlerCalls++;
                return Task.CompletedTask;
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetLevelAsync(1, TestContext.Current.CancellationToken));

        Assert.Equal(0, handlerCalls);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public async Task SetLevelAsync_ThrowsForAnIndexOutsideTheLevels(int level)
    {
        var controller = new LevelController("level-1", ThreeLevels())
        {
            SetLevelHandler = (_, _) => Task.CompletedTask
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.SetLevelAsync(level, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SetLevelAsync_WritesTheIndexAndRemembersIt()
    {
        var receivedLevel = -1;
        CancellationToken receivedToken = default;

        using var cancellationTokenSource = new CancellationTokenSource();
        var controller = new LevelController("level-1", ThreeLevels())
        {
            SetLevelHandler = (level, cancellationToken) =>
            {
                receivedLevel = level;
                receivedToken = cancellationToken;
                return Task.CompletedTask;
            }
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        await controller.SetLevelAsync(1, cancellationTokenSource.Token);

        Assert.Equal(1, receivedLevel);
        Assert.Equal(cancellationTokenSource.Token, receivedToken);
        Assert.Equal(1, controller.Level);
    }

    [Fact]
    public async Task AcquireAsync_RunsTheAcquireHandlerOnce()
    {
        var acquireCalls = 0;
        var controller = new LevelController("level-1", ThreeLevels())
        {
            AcquireHandler = _ =>
            {
                acquireCalls++;
                return Task.CompletedTask;
            }
        };

        await controller.AcquireAsync(TestContext.Current.CancellationToken);
        await controller.AcquireAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, acquireCalls);
        Assert.True(controller.IsAcquired);
    }

    [Fact]
    public async Task ReleaseAsync_ForgetsTheLevelAndTheAcquisition()
    {
        var released = false;
        var controller = new LevelController("level-1", ThreeLevels())
        {
            SetLevelHandler = (_, _) => Task.CompletedTask,
            ReleaseHandler = _ =>
            {
                released = true;
                return Task.CompletedTask;
            }
        };
        await controller.AcquireAsync(TestContext.Current.CancellationToken);
        await controller.SetLevelAsync(1, TestContext.Current.CancellationToken);

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.True(released);
        Assert.Null(controller.Level);
        Assert.False(controller.IsAcquired);
    }

    [Fact]
    public async Task ReleaseAsync_DrivesToTheTopLevelWhenTheHardwareHasNoAutomaticMode()
    {
        int? writtenLevel = null;
        var controller = new LevelController("level-1", ThreeLevels())
        {
            SetLevelHandler = (level, _) =>
            {
                writtenLevel = level;
                return Task.CompletedTask;
            }
        };

        await controller.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, writtenLevel);
    }
}
