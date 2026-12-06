using System.Diagnostics;
using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;

namespace FanControl.Perf.Scenarios;

/// <summary>
/// Real LibreHardwareMonitor reads: each tick is one session update over every (or every matching) fan and
/// temperature sensor, then a read of each, like a watched daemon tick (.issue/001, .issue/002). Read-only: never
/// writes a fan speed.
/// </summary>
/// <remarks>
/// Unelevated, LHM still exposes CPU load-derived and GPU sensors; an elevated shell adds Super I/O and MSR-based
/// ones. Compare runs from the same kind of shell on the same machine only. Keep <c>--spacing-ms</c> long enough
/// for a laptop dGPU to fall asleep if that is what you want to measure.
/// </remarks>
internal sealed class HardwareScenario : IScenario
{
    public string Name => "hw";

    public string Usage => "[--ticks 20] [--spacing-ms 300] [--filter <id substring, e.g. intelcpu>]";

    public string Description => "Time per tick of reading every (or every matching) sensor through the LHM backend.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var ticks = options.Int("ticks", 20);
        var spacingMs = options.Int("spacing-ms", 300);
        var filter = options.String("filter") ?? "";

        var open = Stopwatch.StartNew();
        using var session = await new LhmBackend().OpenAsync(CancellationToken.None);
        var fans = session.Fans.Where(fan => fan.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        var sensors = session.TemperatureSensors.Where(sensor => sensor.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        report.Add("open_ms", open.Elapsed.TotalMilliseconds, "F0");
        report.Add("fans", fans.Length);
        report.Add("temperature_sensors", sensors.Length);

        if (fans.Length + sensors.Length == 0)
        {
            Console.Error.WriteLine("No matching sensors. Check --filter, or run elevated.");
            return 1;
        }

        var scope = ReadScope.Only(fans.Select(fan => fan.Id).Concat(sensors.Select(sensor => sensor.Id)).ToHashSet());
        var total = TimeSpan.Zero;
        var worst = TimeSpan.Zero;
        for (var tick = 0; tick < ticks; tick++)
        {
            await Task.Delay(spacingMs);
            var start = Stopwatch.GetTimestamp();
            await session.UpdateAsync(scope, CancellationToken.None);
            foreach (var fan in fans) await fan.RefreshHandler!(CancellationToken.None);
            foreach (var sensor in sensors) await sensor.RefreshHandler!(CancellationToken.None);
            var elapsed = Stopwatch.GetElapsedTime(start);
            total += elapsed;
            if (elapsed > worst) worst = elapsed;
        }

        report.Add("tick_ms", total.TotalMilliseconds / ticks);
        report.Add("tick_worst_ms", worst.TotalMilliseconds);
        return 0;
    }
}
