using FanControl.App.Abstractions;
using Spectre.Console;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public sealed class SetThermalProfileCommand : Command
{
    private Option<string> IdOption { get; } = new("--id")
    {
        Description = "Thermal profile identifier",
        Required = true
    };

    public SetThermalProfileCommand(IFanControlApp app)
            : base("profile", "Switch the firmware to a thermal profile (see list)")
    {
        Options.Add(IdOption);

        SetAction(async (result, cancellationToken) =>
        {
            var id = result.GetValue(IdOption)
                            ?? throw new InvalidOperationException("--id is required.");

            await app.SetThermalProfileAsync(id, cancellationToken).ConfigureAwait(false);

            var profile = app.ThermalProfiles
                            .SelectMany(control => control.Profiles)
                            .First(candidate => string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));

            AnsiConsole.MarkupLine($"[green]Selected[/] thermal profile [blue]{Markup.Escape(profile.Name)}[/].");
        });
    }
}
