using TinyFanControl.App.Tests.Control;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

public sealed class FanCurveTests
{
    [Fact]
    public void Constructor_SortsPointsByTemperature()
    {
        var curve = new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(50f, 80), (20f, 30), (35f, 55)]);

        Assert.Equal([(20f, 30), (35f, 55), (50f, 80)], curve.Points);
    }

    [Fact]
    public void Constructor_ThrowsWhenTemperaturesDuplicate()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(20f, 30), (20f, 60)]));

        Assert.Contains("unique", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Constructor_ThrowsWhenATemperatureIsNotFinite(float temperature)
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(temperature, 30), (50f, 75)]));

        Assert.Contains("finite", exception.Message);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(101, 100)]
    public void Constructor_ClampsPercentageToRange(int inputPercentage, int expectedPercentage)
    {
        var curve = new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(20f, inputPercentage), (50f, 75)]);

        Assert.Equal(expectedPercentage, curve.Points[0].Percentage);
    }

    [Theory]
    [InlineData(-0.1f)]
    [InlineData(5.1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Constructor_ThrowsWhenTemperatureHysteresisIsInvalid(float invalidHysteresis)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(20f, 30), (50f, 75)], invalidHysteresis));
    }

    [Fact]
    public void Constructor_AcceptsTheMaximumTemperatureHysteresis() =>
        Assert.Equal(5f, new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(20f, 30)], temperatureHysteresisC: 5f).TemperatureHysteresisC);

    [Fact]
    public void Constructor_RejectsMoreThanTheMaximumPoints()
    {
        static FanCurve WithPoints(int count) =>
            new("Case", new TemperatureSensor("sensor-1"), [], Enumerable.Range(0, count).Select(i => ((float)i, i)));

        Assert.Equal(16, WithPoints(16).Points.Count);
        Assert.Contains("at most 16", Assert.Throws<ArgumentException>(() => WithPoints(17)).Message);
    }

    [Fact]
    public void ReducePoints_KeepsTheShape()
    {
        // Flat, then a jump at 70 °C and flat again: only the four corners matter.
        var points = Enumerable.Range(0, 100_000).Select(i => i / 1000f).Select(t => (t, t < 70f ? 20 : 90));

        var reduced = FanCurve.ReducePoints(points);

        Assert.Equal(16, reduced.Count);
        Assert.Superset(new HashSet<(float, int)> { (0f, 20), (69.999f, 20), (70f, 90), (99.999f, 90) }, reduced.ToHashSet());
        Assert.Equal(reduced.OrderBy(point => point.TemperatureC), reduced);
    }

    [Fact]
    public void ReducePoints_LeavesACurveWithinTheLimitAlone() =>
        Assert.Equal([(20f, 30), (50f, 75)], FanCurve.ReducePoints([(50f, 75), (20f, 30)]));

    [Theory]
    [InlineData(1499, 1500)]
    [InlineData(60_001, 60_000)]
    public void Constructor_RejectsAProbeIntervalPastTheLimits(int rejected, int accepted)
    {
        var sensor = new TemperatureSensor("sensor-1");

        Assert.Throws<ArgumentOutOfRangeException>(() => new FanCurve("Case", sensor, [], [(20f, 30)], probeIntervalMs: rejected));
        Assert.Equal(accepted, new FanCurve("Case", sensor, [], [(20f, 30)], probeIntervalMs: accepted).ProbeIntervalMs);
    }

    [Theory]
    [InlineData(20f, 30d)]
    [InlineData(50f, 75d)]
    [InlineData(35f, 52.5d)]
    [InlineData(10f, 30d)]
    [InlineData(80f, 75d)]
    public async Task UpdateTargetAsync_ComputesExpectedPercentage(float currentTemperature, double expectedPercentage)
    {
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(currentTemperature) };
        var curve = new FanCurve("Case", sensor, [], [(20f, 30), (50f, 75)]);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(curve.TargetPercentage);
        Assert.Equal(expectedPercentage, curve.TargetPercentage.Value, 1);
    }

    [Fact]
    public async Task UpdateTargetAsync_ThrowsWhenSensorTemperatureUnavailable()
    {
        var curve = new FanCurve("Case", new TemperatureSensor("sensor-1"), [], [(20f, 30), (50f, 75)]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => curve.UpdateTargetAsync(TestContext.Current.CancellationToken).AsTask());

        Assert.Contains("unavailable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateTargetAsync_UsesSinglePointCurvePercentage()
    {
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(88f) };
        var curve = new FanCurve("Case", sensor, [], [(42f, 61)]);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(61f, curve.TargetPercentage);
    }

    [Fact]
    public async Task UpdateTargetAsync_KeepsTheTargetWithinTemperatureHysteresis()
    {
        var nextTemperature = 20f;
        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(nextTemperature)
        };

        var time = new ManualTime();
        var curve = new FanCurve("Case", sensor, [], [(20f, 30), (50f, 75)], temperatureHysteresisC: 2f, time: time);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(30f, curve.TargetPercentage);

        nextTemperature = 21.5f;
        time.Advance(TimeSpan.FromMilliseconds(FanCurve.DefaultProbeIntervalMs));
        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(30f, curve.TargetPercentage);
        Assert.Equal(20f, curve.TargetTemperatureC);

        nextTemperature = 22.1f;
        time.Advance(TimeSpan.FromMilliseconds(FanCurve.DefaultProbeIntervalMs));
        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(curve.TargetPercentage);
        // Absolute tolerance, not decimal-place rounding: 33.15 sits on a rounding boundary, and a one-ULP
        // float difference (e.g. the JIT fusing the multiply-add) flips it between 33.1 and 33.2.
        Assert.Equal(33.15d, curve.TargetPercentage.Value, 0.001);
        Assert.Equal(22.1f, curve.TargetTemperatureC);
    }

    [Fact]
    public async Task UpdateTargetAsync_UsesCachedSensorTemperature()
    {
        var refreshCount = 0;
        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ =>
            {
                refreshCount++;
                return ValueTask.FromResult<float?>(30f);
            }
        };
        var curve = new FanCurve("Case", sensor, [], [(20f, 30), (50f, 75)], time: new ManualTime());

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, refreshCount);
        Assert.NotNull(curve.TargetPercentage);
    }

    [Fact]
    public async Task UpdateTargetAsync_UpdatesOnEveryTickOfATimerWithTheSamePeriod()
    {
        const int periodMs = FanCurve.MinimumProbeIntervalMs;
        var time = new ManualTime();
        var distinctTargets = new HashSet<float>();
        var temperature = 20f;
        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(temperature += 5)
        };
        var curve = new FanCurve("Case", sensor, [], [(0f, 0), (1000f, 100)], 0f, periodMs, time: time);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        if (curve.TargetPercentage is { } initialTarget)
            distinctTargets.Add(initialTarget);

        for (var tick = 0; tick < 8; tick++)
        {
            // Windows timers fire up to 16 ms early.
            time.Advance(TimeSpan.FromMilliseconds(periodMs + (tick % 2 == 0 ? -16 : 16)));
            await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
            if (curve.TargetPercentage is { } target)
                distinctTargets.Add(target);
        }

        // Every probe moves the temperature, so every probe that ran left its own target.
        Assert.Equal(9, distinctTargets.Count);
    }

    [Fact]
    public async Task Reset_ForgetsTheTargetAndMakesTheProbeDue()
    {
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(40f) };
        var curve = new FanCurve("Case", sensor, [], [(20f, 30)], probeIntervalMs: 60_000);
        Assert.True(curve.IsProbeDue);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(curve.TargetPercentage);
        Assert.False(curve.IsProbeDue);

        curve.Reset();

        Assert.Null(curve.TargetPercentage);
        Assert.Null(curve.TargetTemperatureC);
        Assert.True(curve.IsProbeDue);
    }

    [Fact]
    public async Task UpdateTargetAsync_AfterResetSetsTheTargetWithinTheHysteresis()
    {
        var temperature = 50f;
        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(temperature)
        };
        var curve = new FanCurve("Case", sensor, [], [(20f, 30), (60f, 90)], temperatureHysteresisC: 1f);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        curve.Reset();

        temperature = 50.5f;
        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(curve.TargetPercentage);
        Assert.Equal(75.75d, curve.TargetPercentage.Value, 0.001);
    }

    [Fact]
    public void Evaluate_InterpolatesAndIsFlatOutsideThePoints()
    {
        var sensor = new TemperatureSensor("sensor-1");
        var curve = new FanCurve("Case", sensor, [], [(20f, 30), (60f, 90)]);

        Assert.Equal(30f, curve.Evaluate(10f));
        Assert.Equal(60f, curve.Evaluate(40f));
        Assert.Equal(90f, curve.Evaluate(80f));
    }

    [Fact]
    public async Task TimeUntilNextProbe_IsZeroBeforeFirstProbeAndAfterReset()
    {
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(40f) };
        var curve = new FanCurve("Case", sensor, [], [(20f, 30)], probeIntervalMs: 60_000);

        Assert.Equal(TimeSpan.Zero, curve.TimeUntilNextProbe);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        Assert.InRange(curve.TimeUntilNextProbe.TotalMilliseconds, 30_000, 60_000);

        curve.Reset();
        Assert.Equal(TimeSpan.Zero, curve.TimeUntilNextProbe);
    }

    [Fact]
    public async Task TimeUntilNextProbe_CountsDownFromTheLastProbe()
    {
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(40f) };
        var time = new ManualTime();
        var curve = new FanCurve("Case", sensor, [], [(20f, 30)], probeIntervalMs: 60_000, time: time);

        await curve.UpdateTargetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(60), curve.TimeUntilNextProbe);

        time.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal(TimeSpan.FromSeconds(40), curve.TimeUntilNextProbe);
    }

    [Fact]
    public void Equality_UsesIdOnly()
    {
        var sensor = new TemperatureSensor("sensor-1");
        var curve = new FanCurve("Case", sensor, [], [(20f, 30)]);

        Assert.Equal(curve, curve.WithFans([]));
        Assert.NotEqual(curve, new FanCurve("Case", sensor, [], [(20f, 30)]));
    }
}
