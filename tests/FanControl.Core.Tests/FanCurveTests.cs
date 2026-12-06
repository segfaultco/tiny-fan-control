using FanControl.Core.Models;
using Xunit;

namespace FanControl.Core.Tests;

public sealed class FanCurveTests
{
    [Fact]
    public void Constructor_SortsPointsByTemperature()
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };
        var sensor = new TemperatureSensor("sensor-1");

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(50f, 80), (20f, 30), (35f, 55)]);

        Assert.Collection(
                    curve.Points,
                     point => Assert.Equal((20f, 30), point),
                     point => Assert.Equal((35f, 55), point),
                     point => Assert.Equal((50f, 80), point));
    }

    [Fact]
    public void Constructor_ThrowsWhenTemperaturesDuplicate()
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };
        var sensor = new TemperatureSensor("sensor-1");

        var exception = Assert.Throws<ArgumentException>(() => new FanCurve(
                    fan,
                    sensor,
                    [(20f, 30), (20f, 60)]));

        Assert.Contains("unique", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(101, 100)]
    public void Constructor_ClampsPercentageToRange(int inputPercentage, int expectedPercentage)
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };
        var sensor = new TemperatureSensor("sensor-1");

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(20f, inputPercentage), (50f, 75)]);

        Assert.Equal(expectedPercentage, curve.Points[0].Percentage);
    }

    [Theory]
    [InlineData(-0.1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Constructor_ThrowsWhenTemperatureHysteresisIsInvalid(float invalidHysteresis)
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };
        var sensor = new TemperatureSensor("sensor-1");

        Assert.Throws<ArgumentOutOfRangeException>(() => new FanCurve(
                    fan,
                    sensor,
                     [(20f, 30), (50f, 75)],
                    invalidHysteresis));
    }

    [Theory]
    [InlineData(20f, 30d)]
    [InlineData(50f, 75d)]
    [InlineData(35f, 52.5d)]
    [InlineData(10f, 30d)]
    [InlineData(80f, 75d)]
    public async Task ApplyAsync_ComputesAndAppliesExpectedPercentage(float currentTemperature, double expectedSpeed)
    {
        double? appliedSpeed = null;
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (speed, _) =>
                {
                    appliedSpeed = speed;
                    return Task.CompletedTask;
                }
            }
        };

        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(currentTemperature)
        };

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(20f, 30), (50f, 75)]);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(appliedSpeed);
        Assert.Equal(expectedSpeed, appliedSpeed.Value, 1);
    }

    [Fact]
    public async Task ApplyAsync_ThrowsWhenSensorTemperatureUnavailable()
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };
        var sensor = new TemperatureSensor("sensor-1");

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(20f, 30), (50f, 75)]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => curve.ApplyAsync(TestContext.Current.CancellationToken));

        Assert.Contains("unavailable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplyAsync_UsesSinglePointCurvePercentage()
    {
        double? appliedSpeed = null;
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (speed, _) =>
                {
                    appliedSpeed = speed;
                    return Task.CompletedTask;
                }
            }
        };

        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(88f)
        };

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(42f, 61)]);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(61d, appliedSpeed);
    }

    [Fact]
    public async Task ApplyAsync_SkipsUpdateWithinTemperatureHysteresis()
    {
        var appliedSpeeds = new List<double>();
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (speed, _) =>
                {
                    appliedSpeeds.Add(speed);
                    return Task.CompletedTask;
                }
            }
        };

        var nextTemperature = 20f;
        var sensor = new TemperatureSensor("sensor-1", probeIntervalMs: 1)
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(nextTemperature)
        };

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(20f, 30), (50f, 75)],
                     temperatureHysteresisC: 2f,
                     probeIntervalMs: 1);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        nextTemperature = 21.5f;
        await Task.Delay(5, TestContext.Current.CancellationToken);
        await sensor.Refresh(TestContext.Current.CancellationToken);
        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        nextTemperature = 22.1f;
        await Task.Delay(5, TestContext.Current.CancellationToken);
        await sensor.Refresh(TestContext.Current.CancellationToken);
        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, appliedSpeeds.Count);
        Assert.Equal(30d, appliedSpeeds[0], 1);
        // Absolute tolerance, not decimal-place rounding: 33.15 sits on a rounding boundary, and a one-ULP
        // float difference (e.g. the JIT fusing the multiply-add) flips it between 33.1 and 33.2.
        Assert.Equal(33.15d, appliedSpeeds[1], 0.001);
    }

    [Fact]
    public async Task ApplyAsync_UsesCachedSensorTemperature()
    {
        var refreshCount = 0;
        var appliedCount = 0;

        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) =>
                {
                    appliedCount++;
                    return Task.CompletedTask;
                }
            }
        };

        var sensor = new TemperatureSensor("sensor-1")
        {
            RefreshHandler = _ =>
            {
                refreshCount++;
                return ValueTask.FromResult<float?>(30f);
            }
        };

        var curve = new FanCurve(
                    fan,
                    sensor,
                     [(20f, 30), (50f, 75)]);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);
        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, refreshCount);
        Assert.Equal(1, appliedCount);
    }

    [Fact]
    public async Task ApplyAsync_SkipsUpdateWhenDesiredPercentageUnchanged()
    {
        var appliedCount = 0;
        var nextTemperature = 31f;

        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) =>
                {
                    appliedCount++;
                    return Task.CompletedTask;
                }
            }
        };

        var sensor = new TemperatureSensor("sensor-1", probeIntervalMs: 1)
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(nextTemperature)
        };

        var curve = new FanCurve(
                    fan,
                    sensor,
                    [(20f, 30), (40f, 30), (60f, 80)],
                    temperatureHysteresisC: 1f);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        nextTemperature = 33f;
        await Task.Delay(5, TestContext.Current.CancellationToken);
        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, appliedCount);
    }

    [Fact]
    public async Task ApplyAsync_WithMultipleCurvesBoundToSameSensor_RespectsProbeIntervalSafeguard()
    {
        var sensorRefreshCount = 0;
        var nextTemperature = 35f;

        var sharedSensor = new TemperatureSensor("sensor-shared", probeIntervalMs: 10_000)
        {
            RefreshHandler = _ =>
            {
                sensorRefreshCount++;
                return ValueTask.FromResult<float?>(nextTemperature);
            }
        };

        var fan1 = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };

        var fan2 = new FanDevice("fan-2")
        {
            FanController = new FanController("control-2")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };

        var curve1 = new FanCurve(
                    fan1,
                    sharedSensor,
                    [(20f, 30), (50f, 75)]);

        var curve2 = new FanCurve(
                    fan2,
                    sharedSensor,
                    [(20f, 25), (50f, 70)]);

        await curve1.ApplyAsync(TestContext.Current.CancellationToken);
        await curve2.ApplyAsync(TestContext.Current.CancellationToken);

        nextTemperature = 40f;
        await curve1.ApplyAsync(TestContext.Current.CancellationToken);
        await curve2.ApplyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, sensorRefreshCount);
    }

    [Fact]
    public async Task ApplyAsync_AppliesOnEveryTickOfATimerWithTheSamePeriod()
    {
        // The 10% early-tick allowance (25 ms here) must exceed Windows timer granularity (~15.6 ms).
        const int periodMs = 250;
        var applied = 0;
        var temperature = 20f;
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) =>
                {
                    applied++;
                    return Task.CompletedTask;
                }
            }
        };
        var sensor = new TemperatureSensor("sensor-1", periodMs)
        {
            RefreshHandler = _ => ValueTask.FromResult<float?>(temperature += 5)
        };
        var curve = new FanCurve(fan, sensor, [(0f, 0), (1000f, 100)], 0f, periodMs);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(periodMs));
        for (var tick = 0; tick < 8; tick++)
        {
            await timer.WaitForNextTickAsync(TestContext.Current.CancellationToken);
            await curve.ApplyAsync(TestContext.Current.CancellationToken);
        }

        // A thread-pool stall under parallel test load can deliver a late tick and then an on-time one back to
        // back, so allow one skip. The old strict elapsed >= interval check applied on only about half the ticks.
        Assert.InRange(applied, 8, 9);
    }

    [Fact]
    public async Task ApplyAsync_DrivesEveryFanEvenWhenOneRejectsTheUpdate()
    {
        var applied = new List<string>();
        FanDevice Fan(string id, bool fails) => new(id)
        {
            FanController = new FanController($"control-{id}")
            {
                UpdateSpeedHandler = (_, _) =>
                {
                    if (fails) throw new InvalidOperationException($"{id} is stuck.");
                    applied.Add(id);
                    return Task.CompletedTask;
                }
            }
        };

        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(50f) };
        var curve = new FanCurve("Case", sensor, [Fan("fan-1", false), Fan("fan-2", true), Fan("fan-3", false)], [(20f, 30), (60f, 90)]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => curve.ApplyAsync(TestContext.Current.CancellationToken));

        Assert.Contains("fan-2", exception.Message);
        Assert.Equal(["fan-1", "fan-3"], applied);
        Assert.Null(curve.LastAppliedPercentage);
    }

    [Fact]
    public async Task ReleaseAsync_ReleasesEveryFanEvenWhenOneFails()
    {
        var released = new List<string>();
        FanDevice Fan(string id, bool fails) => new(id)
        {
            FanController = new FanController($"control-{id}")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask,
                ReleaseHandler = _ =>
                {
                    if (fails) throw new InvalidOperationException($"{id} is stuck.");
                    released.Add(id);
                    return Task.CompletedTask;
                }
            }
        };

        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(50f) };
        var curve = new FanCurve("Case", sensor, [Fan("fan-1", false), Fan("fan-2", true), Fan("fan-3", false)], [(20f, 30), (60f, 90)]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => curve.ReleaseAsync(TestContext.Current.CancellationToken));

        Assert.Contains("fan-2", exception.Message);
        Assert.Equal(["fan-1", "fan-3"], released);
    }

    [Fact]
    public async Task ApplyAsync_TakesReleasedFansOverAgainAtTheSameTemperature()
    {
        var appliedSpeeds = new List<float>();
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (speed, _) =>
                {
                    appliedSpeeds.Add(speed);
                    return Task.CompletedTask;
                },
                ReleaseHandler = _ => Task.CompletedTask
            }
        };
        var sensor = new TemperatureSensor("sensor-1", probeIntervalMs: 1) { RefreshHandler = _ => ValueTask.FromResult<float?>(40f) };
        var curve = new FanCurve(fan, sensor, [(20f, 30), (60f, 90)], temperatureHysteresisC: 5f, probeIntervalMs: 1);

        await curve.ApplyAsync(TestContext.Current.CancellationToken);
        await curve.ReleaseAsync(TestContext.Current.CancellationToken);
        await Task.Delay(5, TestContext.Current.CancellationToken);
        await curve.ApplyAsync(TestContext.Current.CancellationToken);

        // Neither hysteresis nor the unchanged speed may keep a released fan under firmware control.
        Assert.Equal([60f, 60f], appliedSpeeds);
        Assert.Equal(60f, curve.LastAppliedPercentage);
    }

    [Fact]
    public async Task IsProbeDue_IsFalseRightAfterAProbe()
    {
        var sensor = new TemperatureSensor("sensor-1") { RefreshHandler = _ => ValueTask.FromResult<float?>(40f) };
        var curve = new FanCurve("Case", sensor, [], [(20f, 30)], probeIntervalMs: 60_000);

        Assert.True(curve.IsProbeDue);
        await curve.ApplyAsync(TestContext.Current.CancellationToken);
        Assert.False(curve.IsProbeDue);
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
