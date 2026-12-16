using System.CommandLine;
using Spectre.Console;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Commands;

public sealed class SetThermalProfileCommand : Command
{
    private Option<string> IdOption { get; } = new("--id")
    {
        Description = "Thermal profile identifier",
        Required = true
    };

    public SetThermalProfileCommand(IDaemonClient client, IAnsiConsole console)
        : base("thermal-profile", "Switch the firmware to a thermal profile (see list)")
    {
        Options.Add(IdOption);

        SetAction(async (result, cancellationToken) =>
        {
            var id = result.GetRequiredValue(IdOption);

            var snapshot = await client.SetThermalProfileAsync(id, cancellationToken).ConfigureAwait(false);

            console.MarkupLineInterpolated($"[green]Selected[/] thermal profile [blue]{snapshot.FindProfile(id)?.Name ?? id}[/].");
        });
    }
}
