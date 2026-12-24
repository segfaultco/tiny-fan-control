using TinyFanControl.App.Control;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests.Control;

public sealed class QuantizedStrategyTests
{
    private static readonly FanLevel[] Levels =
    [
        new("Off", 0),
        new("Low", 40),
        new("Medium", 70),
        new("High", 100),
    ];

    private static LevelController Fan(List<int> writes) => new("c", Levels)
    {
        SetLevelHandler = (level, _) => { writes.Add(level); return Task.CompletedTask; },
    };

    [Theory]
    [InlineData(null, 10f, 0)]
    [InlineData(null, 20f, 1)]
    [InlineData(null, 54.9f, 1)]
    [InlineData(null, 100f, 3)]
    [InlineData(1, 57f, 1)]
    [InlineData(1, 58f, 2)]
    [InlineData(2, 53f, 2)]
    [InlineData(2, 52f, 1)]
    [InlineData(0, 95f, 3)]
    [InlineData(3, 10f, 0)]
    public void NextLevel_FollowsTheTargetAcrossTheBands(int? current, float target, int expected) =>
        Assert.Equal(expected, QuantizedStrategy.NextLevel(Levels, current, target));

    [Fact]
    public async Task ApplyAsync_TakesTheNearestLevelFirst()
    {
        var writes = new List<int>();
        var fan = Fan(writes);

        await new QuantizedStrategy(fan, new ManualTime()).ApplyAsync(60, TestContext.Current.CancellationToken);

        Assert.Equal([2], writes);
        Assert.Equal(2, fan.Level);
        Assert.True(fan.IsAcquired);
    }

    [Fact]
    public async Task ApplyAsync_StepsUpAtOnce()
    {
        var writes = new List<int>();
        var strategy = new QuantizedStrategy(Fan(writes), new ManualTime());

        await strategy.ApplyAsync(45, TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(90, TestContext.Current.CancellationToken);

        Assert.Equal([1, 3], writes);
    }

    [Fact]
    public async Task ApplyAsync_WaitsTheMinimumDwellBeforeSteppingDown()
    {
        var time = new ManualTime();
        var writes = new List<int>();
        var strategy = new QuantizedStrategy(Fan(writes), time);

        await strategy.ApplyAsync(60, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(5));
        await strategy.ApplyAsync(10, TestContext.Current.CancellationToken);

        Assert.Equal([2], writes);

        time.Advance(QuantizedStrategy.MinimumDwell);
        await strategy.ApplyAsync(10, TestContext.Current.CancellationToken);

        Assert.Equal([2, 0], writes);
    }

    /// <summary>The curves are planned again after every edit, each time with new strategies.</summary>
    [Fact]
    public async Task ApplyAsync_WaitsTheMinimumDwellAgainInANewPlan()
    {
        var time = new ManualTime();
        var writes = new List<int>();
        var fan = Fan(writes);
        await new QuantizedStrategy(fan, time).ApplyAsync(60, TestContext.Current.CancellationToken);
        time.Advance(QuantizedStrategy.MinimumDwell);

        var strategy = new QuantizedStrategy(fan, time);
        await strategy.ApplyAsync(10, TestContext.Current.CancellationToken);
        Assert.Equal([2], writes);

        time.Advance(QuantizedStrategy.MinimumDwell);
        await strategy.ApplyAsync(10, TestContext.Current.CancellationToken);
        Assert.Equal([2, 0], writes);
    }

    [Fact]
    public async Task ApplyAsync_DoesNotWriteAnUnchangedLevel()
    {
        var writes = new List<int>();
        var strategy = new QuantizedStrategy(Fan(writes), new ManualTime());

        await strategy.ApplyAsync(60, TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(60, TestContext.Current.CancellationToken);

        Assert.Equal([2], writes);
    }

    [Fact]
    public async Task ApplyAsync_HoldsAtABoundary()
    {
        var time = new ManualTime();
        var writes = new List<int>();
        var strategy = new QuantizedStrategy(Fan(writes), time);

        for (var tick = 0; tick < 10; tick++)
        {
            await strategy.ApplyAsync(tick % 2 == 0 ? 54 : 56, TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromSeconds(20));
        }

        Assert.Single(writes);
    }
}
