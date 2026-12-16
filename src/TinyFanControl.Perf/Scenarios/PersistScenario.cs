using System.Diagnostics;
using TinyFanControl.App.Persistence;
using TinyFanControl.Core.Models;

namespace TinyFanControl.Perf.Scenarios;

/// <summary>
/// Saves the state file while another handle holds it open for read without FILE_SHARE_DELETE, the way Windows
/// Defender, the Search indexer and sync tools open a freshly written file.
/// </summary>
internal sealed class PersistScenario : IScenario
{
    public string Name => "persist";

    public string Usage => "[--iterations 10] [--hold-ms 300]";

    public string Description => "State saves that succeed while a scanner briefly holds the file. Healthy: all.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var iterations = options.Int("iterations", 10);
        var holdMs = options.Int("hold-ms", 300);
        var statePath = AppFactory.TempStatePath();

        try
        {
            var persister = new TinyFanControlAppPersister(statePath);
            var sensor = new TemperatureSensor("sensor");
            var fan = new FanDevice("fan") { FanController = new DutyController("control") };
            var state = new TinyFanControlState([new FanCurve(fan, sensor, [(30f, 20), (80f, 100)])], [], null);
            await persister.PersistAsync(state);

            var failures = 0;
            var worst = TimeSpan.Zero;
            for (var i = 0; i < iterations; i++)
            {
                var holder = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var release = Task.Delay(holdMs).ContinueWith(_ => holder.Dispose(), TaskScheduler.Default);

                var start = Stopwatch.GetTimestamp();
                try
                {
                    await persister.PersistAsync(state);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failures++;
                }

                var elapsed = Stopwatch.GetElapsedTime(start);
                if (elapsed > worst) worst = elapsed;
                await release;
            }

            report.Add("persist_ok", iterations - failures);
            report.Add("persist_failed", failures);
            report.Add("persist_worst_ms", worst.TotalMilliseconds, "F0");
            return 0;
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }
}
