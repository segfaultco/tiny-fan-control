using FanControl.App;
using FanControl.App.Abstractions;
using Spectre.Console;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public class ListCommand : Command
{
    public ListCommand(IFanControlApp app) : base("list", "List all fans and temperature sensors")
    {
        SetAction(async (result) =>
        {
            await ExecuteAsync(app);
        });
    }

    private async Task ExecuteAsync(IFanControlApp app)
    {
        await app.RefreshAsync();

        var fans = await app.RetrieveFansAsync();
        var sensors = await app.RetrieveTemperatureSensorsAsync();

        AnsiConsole.Write(new Rule("[blue]Fan Control - Hardware List[/]").RuleStyle("grey"));

        if (fans.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[yellow]Fans[/]");

            var fanTable = new Table()
                .Border(TableBorder.Rounded)
                .AddColumn("ID", c => c.NoWrap())
                .AddColumn("Name")
                .AddColumn("Speed (RPM)", c => c.RightAligned())
                .AddColumn("Controllable", c => c.Centered());

            foreach (var fan in fans)
            {
                fanTable.AddRow(
                    fan.Id,
                    fan.Name,
                    fan.CurrentSpeed?.ToString("F0") + " rpm" ?? "N/A",
                    fan.IsControllable ? "[green]Yes[/]" : "[red]No[/]"
                );
            }

            AnsiConsole.Write(fanTable);
        }
        else
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[yellow]No fans detected[/]");
        }

        if (sensors.Count > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[yellow]Temperature Sensors[/]");

            var sensorTable = new Table()
                .Border(TableBorder.Rounded)
                .AddColumn("ID", c => c.NoWrap())
                .AddColumn("Name")
                .AddColumn("Temperature", c => c.RightAligned());

            foreach (var sensor in sensors)
            {
                sensorTable.AddRow(
                    sensor.Id,
                    sensor.Name,
                    sensor.CurrentTemperature?.ToString("F1") + " °C" ?? "N/A"
                );
            }

            AnsiConsole.Write(sensorTable);
        }
        else
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[yellow]No temperature sensors detected[/]");
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[grey]Total: {fans.Count} fans, {sensors.Count} sensors[/]");
    }

}
