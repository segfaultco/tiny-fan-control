using System.CommandLine;
using System.CommandLine.Parsing;
using Spectre.Console;
using Spectre.Console.Rendering;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Commands;

public sealed class ListCommand : Command
{
    private Option<bool> WatchOption { get; } = new("--watch")
    {
        Description = "Display live hardware data until interrupted (Ctrl+C)"
    };

    private Option<int> IntervalOption { get; } = new("--interval")
    {
        Description = "Refresh interval in milliseconds for watch mode",
        DefaultValueFactory = _ => 2000, // as often as the service reads the hardware
        CustomParser = ParseInterval
    };

    public ListCommand(IDaemonClient client, IAnsiConsole console) : base("list", "List all fans and temperature sensors")
    {
        Options.Add(WatchOption);
        Options.Add(IntervalOption);

        SetAction(async (result, cancellationToken) =>
        {
            var dashboard = await GetDashboardAsync().ConfigureAwait(false);

            if (!result.GetValue(WatchOption))
            {
                console.Write(dashboard);
            }
            else if (console.Profile.Out.IsTerminal)
            {
                await console
                    .Live(dashboard)
                    .AutoClear(false)
                    .Overflow(VerticalOverflow.Ellipsis)
                    .Cropping(VerticalOverflowCropping.Top)
                    .StartAsync(context => WatchAsync(context.UpdateTarget)).ConfigureAwait(false);
            }
            else
            {
                // A file can't be drawn over, so the tables follow each other.
                console.Write(dashboard);
                await WatchAsync(console.Write).ConfigureAwait(false);
            }

            async Task WatchAsync(Action<IRenderable> show)
            {
                while (true)
                {
                    await Task.Delay(result.GetValue(IntervalOption), cancellationToken).ConfigureAwait(false);
                    show(await GetDashboardAsync().ConfigureAwait(false));
                }
            }

            async Task<IRenderable> GetDashboardAsync() =>
                Dashboard.Of(await client.GetSnapshotAsync(cancellationToken).ConfigureAwait(false));
        });
    }

    private static int ParseInterval(ArgumentResult result)
    {
        if (!int.TryParse(result.Tokens[0].Value, out var milliseconds) || milliseconds <= 0)
        {
            result.AddError("--interval must be a whole number greater than 0.");
        }

        return milliseconds;
    }
}
