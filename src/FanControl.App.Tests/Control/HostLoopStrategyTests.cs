using FanControl.App.Control;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.Control;

public sealed class HostLoopStrategyTests
{
    [Fact]
    public async Task ApplyAsync_AcquiresThenWritesTheSnappedDuty()
    {
        var events = new List<string>();
        var duty = new DutyController("c", 20, 80, 5)
        {
            AcquireHandler = _ =>
            {
                events.Add("acquire");
                return Task.CompletedTask;
            },
            SetDutyHandler = (value, _) =>
            {
                events.Add($"write {value}");
                return Task.CompletedTask;
            },
        };

        await HostLoopStrategy.For(duty).ApplyAsync(42.4f, TestContext.Current.CancellationToken);

        Assert.True(duty.IsAcquired);
        Assert.Equal(["acquire", "write 40"], events);
    }

    [Fact]
    public async Task ApplyAsync_SkipsAChangeSmallerThanTheMinimum()
    {
        var writes = new List<float>();
        var duty = new DutyController("c") { SetDutyHandler = (value, _) => { writes.Add(value); return Task.CompletedTask; } };
        var strategy = HostLoopStrategy.For(duty);

        await strategy.ApplyAsync(50, TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(50.1f, TestContext.Current.CancellationToken);

        Assert.Equal([50f], writes);
    }

    [Fact]
    public async Task ApplyAsync_WritesAgainAfterARelease()
    {
        var acquisitions = 0;
        var writes = new List<float>();
        var duty = new DutyController("c")
        {
            AcquireHandler = _ =>
            {
                acquisitions++;
                return Task.CompletedTask;
            },
            ReleaseHandler = _ => Task.CompletedTask,
            SetDutyHandler = (value, _) => { writes.Add(value); return Task.CompletedTask; },
        };
        var strategy = HostLoopStrategy.For(duty);

        await strategy.ApplyAsync(50, TestContext.Current.CancellationToken);
        await duty.ReleaseAsync(TestContext.Current.CancellationToken);
        await strategy.ApplyAsync(50, TestContext.Current.CancellationToken);

        Assert.Equal([50f, 50f], writes);
        Assert.Equal(2, acquisitions);
        Assert.True(duty.IsAcquired);
    }

    [Fact]
    public async Task ApplyAsync_WritesTheBoostForABoostController()
    {
        var writes = new List<float>();
        var boost = new BoostController("b", 60) { SetBoostHandler = (value, _) => { writes.Add(value); return Task.CompletedTask; } };

        await HostLoopStrategy.For(boost).ApplyAsync(90, TestContext.Current.CancellationToken);

        Assert.Equal([60f], writes);
        Assert.Equal(60, boost.Boost);
    }
}
