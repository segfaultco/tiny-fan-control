using System.Diagnostics;
using System.Diagnostics.Metrics;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Simulation;

namespace TinyFanControl.Perf.Scenarios;

/// <summary>
/// The recurring cost of the service's tick on real hardware, with no client watching: the real
/// <see cref="TinyFanControlApp"/> over the real LibreHardwareMonitor backend plus a simulated controllable fan, one curve
/// bound to a real temperature sensor. After a warm-up, it ticks every 2 s like the service and measures the whole
/// process, so the threads LibreHardwareMonitor's groups keep running count too. What opening costs, once, doesn't.
/// Read-only on real hardware: the curve drives the simulated fan.
/// </summary>
/// <remarks>
/// Only like compares with like. Unelevated, LibreHardwareMonitor gives no CPU temperature on some machines, so the
/// curve may follow a GPU. A laptop's second GPU should be asleep by the end of the warm-up: <c>dgpu_off=0</c> means it
/// wasn't, and its numbers mean something else.
/// </remarks>
internal sealed class IdleTickScenario : IScenario
{
    /// <summary>How often the service ticks with default curves.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    public string Name => "idle-tick";

    public string Usage => "[--warmup-s 60] [--seconds 60] [--sensor <id substring, default the CPU's or any; sim for a simulated one>] [--groups motherboard,cpu,gpu,controller|none]";

    public string Description => "CPU cycles, wakeups and allocations per tick of real hardware with nobody watching, LHM's own threads included.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var warmup = TimeSpan.FromSeconds(options.Int("warmup-s", 60, min: 0));
        var window = TimeSpan.FromSeconds(options.Int("seconds", 60));
        var sensorFilter = options.String("sensor") ?? "";
        var groups = GroupsOf(options.String("groups"));
        var statePath = AppFactory.TempStatePath();

        try
        {
            // On the simulated sensor, the hardware is only opened: what LibreHardwareMonitor costs while nothing reads it.
            var simulatedSensor = sensorFilter.Equals("sim", StringComparison.OrdinalIgnoreCase);
            var lhm = new LhmBackend(groups, NullLogger.Instance);
            using var app = AppFactory.Create(statePath, lhm, SimulatedHardware.Create(includeTemperatureSensor: simulatedSensor));
            await app.InitAsync();
            await app.RefreshAsync(); // The daemon's full refresh right after init.

            // Unelevated, some sensors (e.g. per-core MSR temperatures) give no reading; a curve on one only fails safe.
            var sensor = app.TemperatureSensors
                .Where(s => s.Id.Contains(sensorFilter, StringComparison.OrdinalIgnoreCase) && s.CurrentTemperature is not null)
                .OrderByDescending(s => s.Id.Contains("cpu", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (sensor is null)
            {
                Console.Error.WriteLine($"No temperature sensor with a reading matches '{sensorFilter}'. Sensors: {string.Join(", ", app.TemperatureSensors.Select(s => s.Id))}");
                return 1;
            }

            await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Bench", sensor.Id, [SimulatedHardware.FanId], [(30f, 20), (90f, 100)]));
            report.Add("curve_sensor", sensor.Id);
            report.Add("elevated", Environment.IsPrivilegedProcess ? 1 : 0);

            // Counts the real chips read. It allocates nothing, so it does not disturb alloc_bytes_per_tick.
            var hardwareUpdates = 0L;
            using var listener = new MeterListener();
            listener.SetMeasurementEventCallback<long>((_, updates, tags, _) =>
            {
                if (!SimulatedBackend.BackendId.Equals(tags[0].Value)) hardwareUpdates += updates;
            });
            listener.EnableMeasurementEvents(TinyFanControlMetrics.HardwareUpdates);

            using var timer = new PeriodicTimer(Tick);
            for (var start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < warmup;)
            {
                await timer.WaitForNextTickAsync();
                await app.ApplyCurvesAsync();
            }

            using var process = Process.GetCurrentProcess();
            hardwareUpdates = 0;
            var ticks = 0;
            var tickTime = TimeSpan.Zero;
            var cyclesBefore = ProcessActivity.Cycles(process);
            var wakeupsBefore = ProcessActivity.Wakeups(process);
            var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var compiledBefore = System.Runtime.JitInfo.GetCompiledMethodCount();
            for (var start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < window;)
            {
                await timer.WaitForNextTickAsync();
                var tickStart = Stopwatch.GetTimestamp();
                await app.ApplyCurvesAsync(); // What the daemon calls on an unwatched tick.
                tickTime += Stopwatch.GetElapsedTime(tickStart);
                ticks++;
            }

            // First, before the code below compiles.
            var compiled = System.Runtime.JitInfo.GetCompiledMethodCount() - compiledBefore;

            // Every thread's allocations and cycles, not only the tick's: a background thread costs as much.
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
            var cycles = ProcessActivity.Cycles(process) - cyclesBefore;
            var wakeups = ProcessActivity.Between(wakeupsBefore, ProcessActivity.Wakeups(process));

            report.Add("ticks", ticks);
            report.Add("idle_tick_ms", tickTime.TotalMilliseconds / ticks);
            report.Add("cpu_mcycles_per_tick", cycles / 1e6 / ticks, "F3");
            report.Add("wakeups_per_tick", (double)wakeups / ticks);
            report.Add("alloc_bytes_per_tick", (double)allocated / ticks);
            report.Add("hw_updates_per_tick", (double)hardwareUpdates / ticks);
            report.Add("jit_methods", (int)compiled); // Above 0, the window paid for compiling too.
            if (DiscreteGpuOff() is { } off) report.Add("dgpu_off", off ? 1 : 0);

            process.Refresh();
            report.Add("threads", process.Threads.Count);
            report.Add("handles", process.HandleCount);
            report.Add("managed_heap_kb", GC.GetTotalMemory(forceFullCollection: true) / 1024);
            report.Add("private_mb", process.PrivateMemorySize64 / (1024.0 * 1024.0), "F1");
            return 0;
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }

    /// <summary>The LibreHardwareMonitor groups named, or all of them, as the service opens by default.</summary>
    private static LhmOptions GroupsOf(string? names)
    {
        if (names is null) return new LhmOptions();
        if (names.Equals("none", StringComparison.OrdinalIgnoreCase)) return new LhmOptions { Motherboard = false, Cpu = false, Gpu = false, Controller = false };

        var set = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] known = ["motherboard", "cpu", "gpu", "controller"];
        if (set.FirstOrDefault(name => !known.Contains(name, StringComparer.OrdinalIgnoreCase)) is { } unknown)
            throw new UsageException($"Unknown group '{unknown}'. Known: {string.Join(", ", known)}.");

        return new LhmOptions
        {
            Motherboard = set.Contains("motherboard"),
            Cpu = set.Contains("cpu"),
            Gpu = set.Contains("gpu"),
            Controller = set.Contains("controller"),
        };
    }

    /// <summary>Whether the NVIDIA or AMD GPUs are powered off, or <see langword="null"/> when there are none.</summary>
    private static bool? DiscreteGpuOff()
    {
        var power = GpuPower.Find();
        bool? off = null;
        foreach (var type in (HardwareType[])[HardwareType.GpuNvidia, HardwareType.GpuAmd])
        {
            if (power.Has(type)) off = (off ?? true) && power.IsOff(type);
        }

        return off;
    }
}
