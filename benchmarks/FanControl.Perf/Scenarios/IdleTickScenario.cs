using System.Diagnostics;
using FanControl.App;
using FanControl.App.Abstractions;
using FanControl.Core.Hardware.Providers;

namespace FanControl.Perf.Scenarios;

/// <summary>
/// The service's tick with no client watching: the real <see cref="FanControlApp"/> over the real
/// LibreHardwareMonitor provider plus a simulated controllable fan, one curve bound to a real temperature sensor
/// (.issue/003). Read-only on real hardware: the curve drives the simulated fan.
/// </summary>
internal sealed class IdleTickScenario : IScenario
{
    public string Name => "idle-tick";

    public string Usage => "[--ticks 5] [--spacing-ms 2000] [--sensor <id substring, default intelcpu>]";

    public string Description => "Daemon tick time with nobody watching. Should read only the curve's sensor.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var ticks = options.Int("ticks", 5);
        var spacingMs = options.Int("spacing-ms", 2000);
        var sensorFilter = options.String("sensor") ?? "intelcpu";
        var statePath = AppFactory.TempStatePath();

        try
        {
            using var hardware = new LibreHardwareMonitorProvider();
            var app = AppFactory.Create(statePath, hardware, new SimulatedProvider(includeTemperatureSensor: false));
            await app.InitAsync();

            var sensor = app.TemperatureSensors.FirstOrDefault(s => s.Id.Contains(sensorFilter, StringComparison.OrdinalIgnoreCase));
            if (sensor is null)
            {
                Console.Error.WriteLine($"No temperature sensor matches '{sensorFilter}'. Sensors: {string.Join(", ", app.TemperatureSensors.Select(s => s.Id))}");
                return 1;
            }

            await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Bench", sensor.Id, [SimulatedProvider.FanId], [(30f, 20), (90f, 100)]));
            await app.RefreshAsync(); // The daemon's full refresh right after init.

            // What the daemon calls on an unwatched tick. Builds before ApplyCurvesAsync existed refreshed everything.
            var applyCurves = typeof(FanControlApp).GetMethod("ApplyCurvesAsync", [typeof(CancellationToken)]);
            Func<Task> tick = applyCurves is null
                ? () => app.RefreshAsync()
                : () => (Task)applyCurves.Invoke(app, [CancellationToken.None])!;
            report.Add("tick_call", applyCurves is null ? "RefreshAsync" : "ApplyCurvesAsync");
            report.Add("curve_sensor", sensor.Id);

            var total = TimeSpan.Zero;
            for (var i = 0; i < ticks; i++)
            {
                await Task.Delay(spacingMs);
                var start = Stopwatch.GetTimestamp();
                await tick();
                total += Stopwatch.GetElapsedTime(start);
            }

            report.Add("idle_tick_ms", total.TotalMilliseconds / ticks);
            return 0;
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }
}
