using FanControl.App.Abstractions;

namespace FanControl.Perf.Scenarios;

/// <summary>
/// Attaches a curve, then "dies" without <c>StopAsync</c> (crash, kill, or a Windows shutdown that doesn't wait)
/// and starts a second app on the same state file. Simulated hardware only.
/// </summary>
internal sealed class UncleanExitScenario : IScenario
{
    public string Name => "unclean-exit";

    public string Usage => "";

    public string Description => "Whether an attached curve survives an exit without a clean stop. Healthy: 1/1.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        var statePath = AppFactory.TempStatePath();

        try
        {
            var app = AppFactory.Create(statePath, SimulatedHardware.Create(includeTemperatureSensor: true));
            await app.InitAsync();
            await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Bench", SimulatedHardware.SensorId, [SimulatedHardware.FanId], [(30f, 20), (90f, 100)]));

            // No StopAsync: the process "ends" here.
            var restarted = AppFactory.Create(statePath, SimulatedHardware.Create(includeTemperatureSensor: true));
            await restarted.InitAsync();

            var kept = restarted.FanCurves.Count;
            report.Add("curves_kept", $"{kept}/1");
            return 0;
        }
        finally
        {
            AppFactory.DeleteState(statePath);
        }
    }
}
