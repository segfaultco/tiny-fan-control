using System.CommandLine;
using Spectre.Console;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Commands;

public sealed class SetFanModeCommand : Command
{
    private Option<string> FanIdOption { get; } = new("--fan-id")
    {
        Description = "Fan identifier",
        Required = true
    };

    private Option<FanModeDto> ModeOption { get; } = new("--mode")
    {
        Description = "auto leaves the fan to its firmware; curve lets its curve drive it",
        Required = true
    };

    public SetFanModeCommand(IDaemonClient client, IAnsiConsole console)
        : base("fan-mode", "Leave a fan to its firmware (auto) or let its curve drive it (curve)")
    {
        Options.Add(FanIdOption);
        Options.Add(ModeOption.AcceptOnlyFromAmong(StringComparer.OrdinalIgnoreCase, "auto", "curve"));

        SetAction(async (result, cancellationToken) =>
        {
            var fanId = result.GetRequiredValue(FanIdOption);
            var mode = result.GetRequiredValue(ModeOption);

            var snapshot = await client.SetFanModeAsync(fanId, mode, cancellationToken).ConfigureAwait(false);

            var outcome = mode == FanModeDto.Curve ? "now follows its curve" : "is left to its firmware (Auto)";
            console.MarkupLineInterpolated($"[green]Fan[/] [blue]{snapshot.FindFan(fanId)?.Name}[/] ([grey]{fanId}[/]) {outcome}.");
        });
    }
}
