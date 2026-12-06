using System.Diagnostics;
using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.Hardware.Lhm;

namespace FanControl.Perf.Scenarios;

/// <summary>
/// The service's tick with no client watching: the real <see cref="FanControlApp"/> over the real
/// LibreHardwareMonitor backend plus a simulated controllable fan, one curve bound to a real temperature sensor
/// (.issue/003). Read-only on real hardware: the curve drives the simulated fan.
/// </summary>
internal sealed class IdleTickScenario : IScenario
{
    public string Name => "idle-tick";

    public string Usage => "[--ticks 5] [--spacing-ms 2000] [--sensor <id substring, default intelcpu>]";

    public string Description => "Daemon tick time and memory with nobody watching. Should read only the curve's sensor.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var ticks = options.Int("ticks", 5);
        var spacingMs = options.Int("spacing-ms", 2000);
        var sensorFilter = options.String("sensor") ?? "intelcpu";
        var statePath = AppFactory.TempStatePath();

        try
        {
            using var app = AppFactory.Create(statePath, new LhmBackend(), SimulatedHardware.Create(includeTemperatureSensor: false));
            await app.InitAsync();
            await app.RefreshAsync(); // The daemon's full refresh right after init.

            // Unelevated, some sensors (e.g. per-core MSR temperatures) give no reading; a curve on one only fails safe.
            var sensor = app.TemperatureSensors.FirstOrDefault(s =>
                s.Id.Contains(sensorFilter, StringComparison.OrdinalIgnoreCase) && s.CurrentTemperature is not null);
            if (sensor is null)
            {
                Console.Error.WriteLine($"No temperature sensor with a reading matches '{sensorFilter}'. Sensors: {string.Join(", ", app.TemperatureSensors.Select(s => s.Id))}");
                return 1;
            }

            await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Bench", sensor.Id, [SimulatedHardware.FanId], [(30f, 20), (90f, 100)]));
            report.Add("curve_sensor", sensor.Id);

            var total = TimeSpan.Zero;
            var allocated = 0L;
            for (var i = 0; i < ticks; i++)
            {
                await Task.Delay(spacingMs);
                var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                var start = Stopwatch.GetTimestamp();
                await app.ApplyCurvesAsync(); // What the daemon calls on an unwatched tick.
                total += Stopwatch.GetElapsedTime(start);
                allocated += GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
            }

            report.Add("idle_tick_ms", total.TotalMilliseconds / ticks);
            report.Add("alloc_bytes_per_tick", allocated / ticks);
            report.Add("managed_heap_kb", GC.GetTotalMemory(forceFullCollection: true) / 1024);
            report.Add("private_mb", Process.GetCurrentProcess().PrivateMemorySize64 / (1024.0 * 1024.0), "F1");
            return 0;
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }
}
