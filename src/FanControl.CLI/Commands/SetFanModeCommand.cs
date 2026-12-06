using FanControl.App.Abstractions;
using Spectre.Console;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public sealed class SetFanModeCommand : Command
{
    private Option<string> FanIdOption { get; } = new("--fan-id")
    {
        Description = "Fan identifier",
        Required = true
    };

    private Option<FanMode> ModeOption { get; } = new("--mode")
    {
        Description = "auto leaves the fan to its firmware; curve lets its curve drive it",
        Required = true
    };

    public SetFanModeCommand(IFanControlApp app)
            : base("fan-mode", "Leave a fan to its firmware (auto) or let its curve drive it (curve)")
    {
        Options.Add(FanIdOption);
        Options.Add(ModeOption);

        SetAction(async (result, cancellationToken) =>
        {
            var fanId = result.GetValue(FanIdOption)
                            ?? throw new InvalidOperationException("--fan-id is required.");
            var mode = result.GetValue(ModeOption);

            await app.SetFanModeAsync(fanId, mode, cancellationToken).ConfigureAwait(false);

            var fan = app.Fans.First(candidate => string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase));
            var outcome = mode == FanMode.Curve ? "now follows [blue]its curve[/]" : "is left to its firmware (Auto)";

            AnsiConsole.MarkupLine($"[green]Fan[/] [blue]{Markup.Escape(fan.Name)}[/] ([grey]{Markup.Escape(fan.Id)}[/]) {outcome}.");
        });
    }
}
