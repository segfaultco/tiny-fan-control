using FanControl.App.Abstractions;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public class DaemonCommand : Command
{
    private Option<int> IntervalOption { get; } = new("--interval")
    {
        Description = "Refresh interval in milliseconds",
        DefaultValueFactory = _ => 1000
    };

    public DaemonCommand(IFanControlApp app) : base("daemon", "Run as a daemon (no output, periodic refresh)")
    {
        Options.Add(IntervalOption);

        SetAction(async (result, cancellationToken) =>
        {
            var intervalMs = result.GetValue(IntervalOption);

            if (intervalMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(intervalMs), "--interval must be greater than 0.");
            }

            await ExecuteAsync(app, intervalMs, cancellationToken);
        });
    }

    private async Task ExecuteAsync(IFanControlApp app, int intervalMs, CancellationToken cancellationToken)
    {
        await TickAsync(app.RefreshAsync(cancellationToken)).ConfigureAwait(false);

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            // No output, so only the sensors the curves need are read.
            await TickAsync(app.ApplyCurvesAsync(cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs one tick. A curve that fails has already handed its fans back to their firmware, so the failure goes to
    /// stderr and the next tick tries again.
    /// </summary>
    private static async Task TickAsync(Task tick)
    {
        try
        {
            await tick.ConfigureAwait(false);
        }
        catch (FanCurvesFailedException exception)
        {
            await Console.Error.WriteLineAsync(exception.Message).ConfigureAwait(false);
        }
    }
}
