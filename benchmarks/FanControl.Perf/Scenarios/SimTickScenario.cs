using FanControl.App.Abstractions;
using FanControl.Hardware.Simulation;

namespace FanControl.Perf.Scenarios;

/// <summary>
/// The service's unwatched tick over the simulated showcase machine, one curve per kind of fan (duty, levels,
/// firmware curve, boost), with the temperature swinging every tick so the strategies keep writing. Measures what a
/// tick allocates on the ticking thread once warm. Simulated hardware only.
/// </summary>
internal sealed class SimTickScenario : IScenario
{
    public string Name => "sim-tick";

    public string Usage => "[--ticks 10] [--warmup 3] [--spacing-ms 2000]";

    public string Description => "Bytes a warm tick allocates while driving every kind of fan. Healthy: 0, every tick synchronous.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var ticks = options.Int("ticks", 10);
        var warmup = options.Int("warmup", 3);
        var spacingMs = options.Int("spacing-ms", 2000);
        var statePath = AppFactory.TempStatePath();

        try
        {
            var machine = SimulatedBackend.CreateShowcase();
            var cpu = machine.Sensors[0];
            using var app = AppFactory.Create(statePath, machine);
            await app.InitAsync();

            foreach (var fan in machine.Fans.Where(fan => fan.Control is not SimulatedControl.None))
            {
                var fanId = $"{SimulatedBackend.BackendId}:{fan.LocalId}";
                await app.SaveFanCurveAsync(new FanCurveDefinition(
                    null, fan.LocalId, $"{SimulatedBackend.BackendId}:{cpu.LocalId}", [fanId], [(30f, 10), (80f, 100)]));
            }

            var allocated = 0L;
            var writesBefore = 0;
            var synchronousTicks = 0;
            for (var tick = -warmup; tick < ticks; tick++)
            {
                if (tick == 0)
                    writesBefore = machine.Writes;

                cpu.Temperature = tick % 2 == 0 ? 45f : 70f;
                await Task.Delay(spacingMs); // Sensors refresh at most every 2 s, like the daemon's tick.

                // A tick that completes synchronously stays on this thread, so this counts all it allocates.
                var before = GC.GetAllocatedBytesForCurrentThread();
                var applied = app.ApplyCurvesAsync();
                var after = GC.GetAllocatedBytesForCurrentThread();
                var synchronous = applied.IsCompleted;
                await applied;
                if (tick >= 0)
                {
                    allocated += after - before;
                    synchronousTicks += synchronous ? 1 : 0;
                }
            }

            report.Add("ticks", ticks);
            report.Add("synchronous_ticks", synchronousTicks);
            report.Add("writes_per_tick", (double)(machine.Writes - writesBefore) / ticks, "F1");
            report.Add("alloc_bytes_per_tick", allocated / ticks);
            return 0;
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }
}
