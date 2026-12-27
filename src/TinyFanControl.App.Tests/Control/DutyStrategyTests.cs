using Microsoft.Extensions.Logging;
using TinyFanControl.App.Control;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests.Control;

public sealed class DutyStrategyTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private readonly ManualTime time = new();

    private readonly LogRecorder<DutyStrategy> log = new();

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

        await new DutyStrategy(duty, time, log).ApplyAsync(42.4f, Token);

        Assert.True(duty.IsAcquired);
        Assert.Equal(["acquire", "write 40"], events);
    }

    [Fact]
    public async Task ApplyAsync_SkipsAChangeSmallerThanTheMinimum()
    {
        var writes = new List<float>();
        var duty = new DutyController("c") { SetDutyHandler = (value, _) => { writes.Add(value); return Task.CompletedTask; } };
        var strategy = new DutyStrategy(duty, time, log);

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
        var strategy = new DutyStrategy(duty, time, log);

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

        await new BoostStrategy(boost).ApplyAsync(90, Token);

        Assert.Equal([60f], writes);
        Assert.Equal(60, boost.Boost);
    }

    [Fact]
    public async Task NeedsReadBack_NeverForHardwareThatCantTell()
    {
        var duty = new DutyController("c") { SetDutyHandler = (_, _) => Task.CompletedTask };
        var strategy = new DutyStrategy(duty, time, log);

        await strategy.ApplyAsync(50, Token);
        time.Advance(DutyStrategy.CheckInterval);

        Assert.False(strategy.NeedsReadBack);
    }

    [Fact]
    public async Task NeedsReadBack_OnTheTickAfterTheTakeoverThenAtTheInterval()
    {
        var fan = new Fan();
        var strategy = new DutyStrategy(fan.Controller, time, log);
        Assert.False(strategy.NeedsReadBack);

        await TickAsync(fan, strategy, 50);
        Assert.True(strategy.NeedsReadBack);

        await TickAsync(fan, strategy, 50);
        Assert.False(strategy.NeedsReadBack);

        time.Advance(DutyStrategy.CheckInterval - Tick);
        Assert.True(strategy.NeedsReadBack);
        Assert.Equal([50f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_WritesATakeoverAgainThatTheHardwareLost()
    {
        var fan = new Fan { Lost = 1 };
        var strategy = new DutyStrategy(fan.Controller, time, log);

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
        var strategy = new DutyStrategy(fan.Controller, time, log);
        await TickAsync(fan, strategy, 50);
        await TickAsync(fan, strategy, 50);
        fan.Lost = 1;

        await TickAsync(fan, strategy, 60);
        Assert.False(strategy.NeedsReadBack);
        Assert.Equal(50f, fan.Runs);

        time.Advance(DutyStrategy.CheckInterval);
        await TickAsync(fan, strategy, 60);

        Assert.Equal(60f, fan.Runs);
        Assert.Equal([50f, 60f, 60f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_ChecksEveryTickWhoseUpdateReadTheFanAnyway()
    {
        var fan = new Fan { AlwaysRead = true };
        var strategy = new DutyStrategy(fan.Controller, time, log);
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
        var strategy = new DutyStrategy(fan.Controller, time, log);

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
        var strategy = new DutyStrategy(fan.Controller, time, log);

        for (var tick = 0; tick < 6; tick++)
        {
            await TickAsync(fan, strategy, 100);
        }

        Assert.Equal([100f], fan.Writes);
    }

    [Fact]
    public async Task ApplyAsync_AfterARelease_ForgetsWhatTheFanRanBeforeIt()
    {
        var fan = new Fan();
        var strategy = new DutyStrategy(fan.Controller, time, log);
        await TickAsync(fan, strategy, 50);
        await TickAsync(fan, strategy, 50);
        await fan.Controller.ReleaseAsync(Token);

        // The takeover is lost, and the firmware meanwhile runs the fan a little faster than before: no ramp to 90 %.
        fan.Lost = 1;
        await TickAsync(fan, strategy, 90);
        fan.Runs = 60f;
        await TickAsync(fan, strategy, 90);

        Assert.Equal([50f, 90f, 90f], fan.Writes);
        Assert.Equal(90f, fan.Runs);
    }

    [Fact]
    public async Task ApplyAsync_MarksDegradedAFanThatLosesItsDutyWrittenAgain()
    {
        var fan = new Fan { Lost = int.MaxValue };
        var strategy = new DutyStrategy(fan.Controller, time, log);
        await TickAsync(fan, strategy, 50);

        // One lost write is no more than that: it is written again and checked on the next tick.
        await TickAsync(fan, strategy, 50);
        Assert.False(fan.Controller.IsDegraded);
        Assert.True(strategy.NeedsReadBack);

        await TickAsync(fan, strategy, 50);
        Assert.Equal(0f, fan.Controller.RunningDuty);
        Assert.Equal([50f, 50f, 50f], fan.Writes);

        await fan.Controller.ReleaseAsync(Token);
        Assert.False(fan.Controller.IsDegraded);
    }

    [Fact]
    public async Task ApplyAsync_DoesNotMarkDegradedAFanThatLosesAWriteNowAndThen()
    {
        var fan = new Fan { Lost = 1 };
        var strategy = new DutyStrategy(fan.Controller, time, log);
        await TickAsync(fan, strategy, 50);
        await TickAsync(fan, strategy, 50);
        await TickAsync(fan, strategy, 50);
        Assert.Equal(50f, fan.Runs);

        fan.Lost = 1;
        await TickAsync(fan, strategy, 60);
        time.Advance(DutyStrategy.CheckInterval);
        await TickAsync(fan, strategy, 60);

        Assert.Equal(60f, fan.Runs);
        Assert.False(fan.Controller.IsDegraded);
        Assert.Empty(log.Levels);
    }

    [Fact]
    public async Task ApplyAsync_ClearsTheDegradationOnceTheFanRunsItsDuty()
    {
        var fan = new Fan { Lost = int.MaxValue };
        var strategy = new DutyStrategy(fan.Controller, time, log);
        await DegradeAsync(fan, strategy, 50);
        fan.Lost = 0;

        time.Advance(DutyStrategy.CheckInterval);
        await TickAsync(fan, strategy, 50);
        Assert.True(fan.Controller.IsDegraded);

        time.Advance(DutyStrategy.CheckInterval);
        await TickAsync(fan, strategy, 50);
        Assert.False(fan.Controller.IsDegraded);
        Assert.Equal(50f, fan.Runs);
        Assert.Equal([LogLevel.Warning, LogLevel.Information], log.Levels);
    }

    [Fact]
    public async Task ApplyAsync_WritesADegradedFanAgainOnlyAtTheInterval()
    {
        // A driver that holds a floor of 30 %.
        var fan = new Fan { Report = written => MathF.Max(written, 30f) };
        var strategy = new DutyStrategy(fan.Controller, time, log);
        await DegradeAsync(fan, strategy, 10);
        Assert.Equal(30f, fan.Controller.RunningDuty);

        for (var interval = 0; interval < 3; interval++)
        {
            Assert.False(strategy.NeedsReadBack);
            time.Advance(DutyStrategy.CheckInterval);
            await TickAsync(fan, strategy, 10);
        }

        Assert.Equal(6, fan.Writes.Count);
        Assert.Equal(30f, fan.Controller.RunningDuty);
        Assert.Equal([LogLevel.Warning], log.Levels); // once, not on every write
    }

    /// <summary>Runs one tick as the app does: the update reads the fan when the strategy asks, then the strategy applies.</summary>
    private async Task TickAsync(Fan fan, DutyStrategy strategy, float target)
    {
        fan.Read = fan.AlwaysRead || strategy.NeedsReadBack;
        await strategy.ApplyAsync(target, Token);
        fan.Step();
        time.Advance(Tick);
    }

    /// <summary>Takes the fan over, then checks it twice: a fan that doesn't take its duty is degraded by then.</summary>
    private async Task DegradeAsync(Fan fan, DutyStrategy strategy, float target)
    {
        for (var tick = 0; tick < 3; tick++)
        {
            await TickAsync(fan, strategy, target);
        }

        Assert.True(fan.Controller.IsDegraded);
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
