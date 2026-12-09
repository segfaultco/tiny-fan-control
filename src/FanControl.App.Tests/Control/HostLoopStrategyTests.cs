using FanControl.App.Control;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.Control;

public sealed class HostLoopStrategyTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private readonly ManualTime time = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

        await HostLoopStrategy.For(duty, time).ApplyAsync(42.4f, Token);

        Assert.True(duty.IsAcquired);
        Assert.Equal(["acquire", "write 40"], events);
    }

    [Fact]
    public async Task ApplyAsync_SkipsAChangeSmallerThanTheMinimum()
    {
        var writes = new List<float>();
        var duty = new DutyController("c") { SetDutyHandler = (value, _) => { writes.Add(value); return Task.CompletedTask; } };
        var strategy = HostLoopStrategy.For(duty, time);

        await strategy.ApplyAsync(50, Token);
        await strategy.ApplyAsync(50.1f, Token);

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
        var strategy = HostLoopStrategy.For(duty, time);

        await strategy.ApplyAsync(50, Token);
        await duty.ReleaseAsync(Token);
        await strategy.ApplyAsync(50, Token);

        Assert.Equal([50f, 50f], writes);
        Assert.Equal(2, acquisitions);
        Assert.True(duty.IsAcquired);
    }

    [Fact]
    public async Task ApplyAsync_WritesTheBoostForABoostController()
    {
        var writes = new List<float>();
        var boost = new BoostController("b", 60) { SetBoostHandler = (value, _) => { writes.Add(value); return Task.CompletedTask; } };

        await HostLoopStrategy.For(boost).ApplyAsync(90, Token);

        Assert.Equal([60f], writes);
        Assert.Equal(60, boost.Boost);
    }

    [Fact]
    public async Task NeedsReadBack_NeverForHardwareThatCantTell()
    {
        var duty = new DutyController("c") { SetDutyHandler = (_, _) => Task.CompletedTask };
        var strategy = HostLoopStrategy.For(duty, time);

        await strategy.ApplyAsync(50, Token);
        time.Advance(DutyCheck.Interval);

        Assert.False(strategy.NeedsReadBack);
    }

    [Fact]
    public async Task NeedsReadBack_OnTheTickAfterTheTakeoverThenAtTheInterval()
    {
        var fan = new Fan();
        var strategy = HostLoopStrategy.For(fan.Controller, time);
        Assert.False(strategy.NeedsReadBack);

        await TickAsync(fan, strategy, 50);
        Assert.True(strategy.NeedsReadBack);

        await TickAsync(fan, strategy, 50);
        Assert.False(strategy.NeedsReadBack);

        time.Advance(DutyCheck.Interval - Tick);
        Assert.True(strategy.NeedsReadBack);
        Assert.Equal([50f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_WritesATakeoverAgainThatTheHardwareLost()
    {
        var fan = new Fan { Lost = 1 };
        var strategy = HostLoopStrategy.For(fan.Controller, time);

        await TickAsync(fan, strategy, 50);
        Assert.Equal(0f, fan.Runs);

        await TickAsync(fan, strategy, 50);
        await TickAsync(fan, strategy, 50);

        Assert.Equal([50f, 50f], fan.Writes);
        Assert.Equal(50f, fan.Runs);
        Assert.False(strategy.NeedsReadBack);
    }

    [Fact]
    public async Task ApplyAsync_ChecksAChangedTargetOnlyAtTheInterval()
    {
        var fan = new Fan();
        var strategy = HostLoopStrategy.For(fan.Controller, time);
        await TickAsync(fan, strategy, 50);
        await TickAsync(fan, strategy, 50);
        fan.Lost = 1;

        await TickAsync(fan, strategy, 60);
        Assert.False(strategy.NeedsReadBack);
        Assert.Equal(50f, fan.Runs);

        time.Advance(DutyCheck.Interval);
        await TickAsync(fan, strategy, 60);

        Assert.Equal(60f, fan.Runs);
        Assert.Equal([50f, 60f, 60f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_ChecksEveryTickWhoseUpdateReadTheFanAnyway()
    {
        var fan = new Fan { AlwaysRead = true };
        var strategy = HostLoopStrategy.For(fan.Controller, time);
        await TickAsync(fan, strategy, 50);
        fan.Lost = 1;

        await TickAsync(fan, strategy, 60);
        await TickAsync(fan, strategy, 60);

        Assert.Equal(60f, fan.Runs);
        Assert.Equal([50f, 60f, 60f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_AgreesWithAReadingWithinTheTolerance()
    {
        // LibreHardwareMonitor truncates 42.7 % to 108/255 of a Nuvoton chip's range, which it reads back as 42.35 %.
        var fan = new Fan { Report = written => MathF.Truncate(written * 2.55f) / 2.55f };
        var strategy = HostLoopStrategy.For(fan.Controller, time);

        await TickAsync(fan, strategy, 42.7f);
        await TickAsync(fan, strategy, 42.7f);

        Assert.Equal([42.7f], fan.Writes);
        Assert.False(strategy.NeedsReadBack);
    }

    [Fact]
    public async Task ApplyAsync_LeavesARampingFanToGetThere()
    {
        // A GPU fan moves a fifth of the way each tick, which is still far from the duty after three ticks.
        var fan = new Fan { Runs = 30f, AlwaysRead = true, Ramp = 0.2f };
        var strategy = HostLoopStrategy.For(fan.Controller, time);

        for (var tick = 0; tick < 6; tick++)
        {
            await TickAsync(fan, strategy, 100);
        }

        Assert.Equal([100f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_GivesUpAFanThatStaysSlowerThanWritten()
    {
        var fan = new Fan { Lost = int.MaxValue };
        var strategy = HostLoopStrategy.For(fan.Controller, time);
        await TickAsync(fan, strategy, 50);

        for (var check = 1; check < DutyCheck.MaxShortfalls; check++)
        {
            await TickAsync(fan, strategy, 50);
        }

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => TickAsync(fan, strategy, 50));
        Assert.Contains("runs at 0 %", failure.Message);
        Assert.Equal(DutyCheck.MaxShortfalls, fan.Writes.Count);
    }

    [Fact]
    public async Task ApplyAsync_KeepsAGivenUpFanWithItsFirmwareForAWhile()
    {
        var fan = new Fan { Lost = int.MaxValue };
        var strategy = HostLoopStrategy.For(fan.Controller, time);
        await GiveUpAsync(fan, strategy);
        await fan.Controller.ReleaseAsync(Token); // as the app does with the fans of a curve that fails
        var writes = fan.Writes.Count;

        // The tick that gave up has already moved the clock on by one tick.
        time.Advance(DutyCheck.GiveUpTime - (2 * Tick));
        await Assert.ThrowsAsync<InvalidOperationException>(() => TickAsync(fan, strategy, 50));
        Assert.Equal(writes, fan.Writes.Count);
        Assert.False(fan.Controller.IsAcquired);

        await TickAsync(fan, strategy, 50);
        Assert.Equal(writes + 1, fan.Writes.Count);
        Assert.True(fan.Controller.IsAcquired);
    }

    [Fact]
    public async Task ApplyAsync_WritesAFasterFanAgainAtTheIntervalButNeverGivesItUp()
    {
        // A driver that holds a floor of 30 %.
        var fan = new Fan { Report = written => MathF.Max(written, 30f) };
        var strategy = HostLoopStrategy.For(fan.Controller, time);
        await TickAsync(fan, strategy, 10);

        for (var interval = 0; interval < DutyCheck.MaxShortfalls + 2; interval++)
        {
            await TickAsync(fan, strategy, 10);
            Assert.False(strategy.NeedsReadBack);
            time.Advance(DutyCheck.Interval);
        }

        Assert.Equal(DutyCheck.MaxShortfalls + 3, fan.Writes.Count);
    }

    /// <summary>Runs one tick as the app does: the update reads the fan when the strategy asks, then the strategy applies.</summary>
    private async Task TickAsync(Fan fan, HostLoopStrategy strategy, float target)
    {
        fan.Read = fan.AlwaysRead || strategy.NeedsReadBack;
        try
        {
            await strategy.ApplyAsync(target, Token);
        }
        finally
        {
            fan.Step();
            time.Advance(Tick);
        }
    }

    private async Task GiveUpAsync(Fan fan, HostLoopStrategy strategy)
    {
        await TickAsync(fan, strategy, 50);
        for (var check = 1; check < DutyCheck.MaxShortfalls; check++)
        {
            await TickAsync(fan, strategy, 50);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => TickAsync(fan, strategy, 50));
    }

    /// <summary>A fan's hardware: what it runs, which writes it loses, and what it reports.</summary>
    private sealed class Fan
    {
        public Fan()
        {
            Controller = new DutyController("c")
            {
                ReleaseHandler = _ => Task.CompletedTask,
                SetDutyHandler = (value, _) =>
                {
                    Writes.Add(value);
                    if (Lost > 0)
                    {
                        Lost--;
                        return Task.CompletedTask;
                    }

                    target = value;
                    if (Ramp is null)
                        Runs = value;

                    return Task.CompletedTask;
                },
                ReadBackHandler = _ => ValueTask.FromResult<float?>(Read ? Report(Runs) : null),
            };
        }

        public DutyController Controller { get; }

        /// <summary>Gets or sets the duty the fan runs.</summary>
        public float Runs { get; set; }

        /// <summary>Gets or sets how many of the next writes the hardware loses.</summary>
        public int Lost { get; set; }

        /// <summary>Gets or sets the fraction of the way to a written duty the fan moves each tick, or null to get there at once.</summary>
        public float? Ramp { get; init; }

        /// <summary>Gets or sets whether every tick reads the fan, as when its curve follows a sensor on its chip.</summary>
        public bool AlwaysRead { get; init; }

        /// <summary>Gets or sets whether this tick's update read the fan.</summary>
        public bool Read { get; set; }

        /// <summary>Gets what the hardware reports for the duty it runs.</summary>
        public Func<float, float> Report { get; init; } = runs => runs;

        public List<float> Writes { get; } = [];

        private float? target;

        /// <summary>Moves a ramping fan toward the duty it was written.</summary>
        public void Step()
        {
            if (Ramp is { } fraction && target is { } set)
                Runs += (set - Runs) * fraction;
        }
    }
}
