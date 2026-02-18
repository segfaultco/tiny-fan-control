using FanControl.App;
using Spectre.Console;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public class ListCommand : Command
{
    public ListCommand(FanControlApp app) : base("list", "List all fans and temperature sensors")
    {
        Option<bool> jsonOption = new("--json")
        {
            Description = "Output as JSON",
            DefaultValueFactory = parseResult => false,
            Aliases = { "--j" }
        };

        Options.Add(jsonOption);

        SetAction(async (result) =>
        {
            await ExecuteAsync(app, false);
        });
    }

    private async Task ExecuteAsync(FanControlApp app, bool json)
    {
        await app.RefreshAsync();

        var fans = app.Fans;
        var sensors = app.TemperatureSensors;

        if (json)
        {
            OutputJson(fans, sensors);
        }
        else
        {
            OutputTable(fans, sensors);
        }
    }

    private void OutputTable(IReadOnlyCollection<Core.Models.FanDevice> fans, IReadOnlyCollection<Core.Models.TemperatureSensor> sensors)
    {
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
                    fan.GetCurrentSpeed()?.ToString("F0") ?? "N/A",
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
                    sensor.GetCurrentTemperature()?.ToString("F1") + " °C" ?? "N/A"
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

    private void OutputJson(IReadOnlyCollection<Core.Models.FanDevice> fans, IReadOnlyCollection<Core.Models.TemperatureSensor> sensors)
    {
        var output = new
        {
            fans = fans.Select(f => new
            {
                id = f.Id,
                name = f.Name,
                speed = f.GetCurrentSpeed(),
                controllable = f.IsControllable
            }),
            sensors = sensors.Select(s => new
            {
                id = s.Id,
                name = s.Name,
                temperature = s.GetCurrentTemperature()
            })
        };

        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(output, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true
        }));
    }
}
