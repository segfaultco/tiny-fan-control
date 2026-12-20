using TinyFanControl.Core.Models;

namespace TinyFanControl.Perf.Scenarios;

/// <summary>
/// A daemon-style <see cref="PeriodicTimer"/> loop over one curve whose probe interval equals the tick period.
/// Measures how many ticks actually reach the fan; timer jitter used to skip ticks.
/// </summary>
internal sealed class TicksScenario : IScenario
{
    public string Name => "ticks";

    public string Usage => "[--period-ms 1000] [--count 20]";

    public string Description => "Curve applies per timer tick when probe interval == tick period. Healthy: 100%.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var periodMs = options.Int("period-ms", FanCurve.MinimumProbeIntervalMs);
        var count = options.Int("count", 20);

        var reads = 0;
        var high = false;

        // Readings alternate between 40 and 60 °C, so every evaluated tick changes the target.
        var sensor = new TemperatureSensor("sensor")
        {
            RefreshHandler = _ =>
            {
                reads++;
                high = !high;
                return ValueTask.FromResult<float?>(high ? 60f : 40f);
            },
        };
        var curve = new FanCurve("ticks", sensor, [], [(0f, 0), (100f, 100)], 0f, periodMs);

        await curve.UpdateTargetAsync();
        var readsBefore = reads;
        var applies = 0;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(periodMs));
        for (var tick = 0; tick < count; tick++)
        {
            await timer.WaitForNextTickAsync();
            var before = curve.TargetPercentage;
            await curve.UpdateTargetAsync();
            if (curve.TargetPercentage != before)
                applies++;
        }

        report.Add("ticks", count);
        report.Add("curve_applies", applies);
        report.Add("curve_applies_pct", 100.0 * applies / count, "F0");
        report.Add("sensor_reads", reads - readsBefore);
        return 0;
    }
}
