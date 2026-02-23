using FanControl.App.Abstractions;
using FanControl.Core.Models;
using Spectre.Console;
using Spectre.Console.Rendering;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public class ListCommand : Command
{
    private Option<bool> WatchOption { get; } = new("--watch", "Display live hardware data until interrupted (Ctrl+C)");
    private Option<int?> IntervalOption { get; } = new("--interval", "Refresh interval in milliseconds for watch mode");

    public ListCommand(IFanControlApp app) : base("list", "List all fans and temperature sensors")
    {
        Options.Add(WatchOption);
        Options.Add(IntervalOption);

        SetAction(async result =>
        {
            var watch = result.GetValue(WatchOption);
            var intervalMs = result.GetValue(IntervalOption) ?? 1000;

            if (intervalMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(intervalMs), "--interval must be greater than 0.");
            }

            await ExecuteAsync(app, watch, intervalMs);
        });
    }

    private async Task ExecuteAsync(IFanControlApp app, bool watch, int intervalMs)
    {
        if (watch)
        {
            await ExecuteWatchAsync(app, intervalMs);
            return;
        }

        await app.RefreshAsync();
        var dashboard = BuildDashboard(app);
        AnsiConsole.Write(dashboard);
    }

    private async Task ExecuteWatchAsync(IFanControlApp app, int intervalMs)
    {
        await app.RefreshAsync();

        await AnsiConsole
                     .Live(BuildDashboard(app))
                    .AutoClear(false)
                    .Overflow(VerticalOverflow.Ellipsis)
                    .Cropping(VerticalOverflowCropping.Top)
                    .StartAsync(async context =>
                    {
                        while (true)
                        {
                            await Task.Delay(intervalMs).ConfigureAwait(false);
                            await app.RefreshAsync().ConfigureAwait(false);

                            var dashboard = BuildDashboard(app);
                            context.UpdateTarget(dashboard);
                        }
                    });
    }

    private static IRenderable BuildDashboard(IFanControlApp app)
    {
        return BuildDashboard(
                    app.Fans,
                    app.FanControllers,
                    app.TemperatureSensors,
                    app.FanCurves);
    }

    private static IRenderable BuildDashboard(
                IReadOnlyCollection<FanDevice> fans,
                IReadOnlyCollection<FanController> controllers,
                IReadOnlyCollection<TemperatureSensor> sensors,
                IReadOnlyCollection<FanCurve> curves)
    {
        var sections = new List<IRenderable>
                        {
                                    new Rule("[blue]Fan Control - Hardware List[/]").RuleStyle("grey")
                        };

        sections.Add(new Markup("\n[yellow]Fans[/]\n"));
        sections.Add(BuildFansTable(fans));

        sections.Add(new Markup("\n[yellow]Fan Controllers[/]\n"));
        sections.Add(BuildControllersTable(controllers, fans));

        sections.Add(new Markup("\n[yellow]Temperature Sensors[/]\n"));
        sections.Add(BuildSensorsTable(sensors));

        sections.Add(new Markup("\n[yellow]Fan Curves[/]\n"));
        sections.Add(BuildCurvesTable(curves));

        sections.Add(new Markup($"\n[grey]Total: {fans.Count} fans, {controllers.Count} controllers, {sensors.Count} sensors, {curves.Count} curves[/]"));

        return new Rows(sections.ToArray());
    }

    private static IRenderable BuildFansTable(IReadOnlyCollection<FanDevice> fans)
    {
        if (fans.Count == 0)
        {
            return new Markup("[yellow]No fans detected[/]");
        }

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
                        fan.CurrentSpeed is null ? "N/A" : $"{fan.CurrentSpeed:F0} rpm",
                        fan.IsControllable ? "[green]Yes[/]" : "[red]No[/]");
        }

        return fanTable;
    }

    private static IRenderable BuildControllersTable(
                IReadOnlyCollection<FanController> controllers,
                IReadOnlyCollection<FanDevice> fans)
    {
        if (controllers.Count == 0)
        {
            return new Markup("[yellow]No fan controllers detected[/]");
        }

        var fanByControllerId = fans
                    .Where(fan => fan.FanController is not null)
                    .GroupBy(fan => fan.FanController!.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var controllerTable = new Table()
                    .Border(TableBorder.Rounded)
                    .AddColumn("ID", c => c.NoWrap())
                    .AddColumn("Name")
                    .AddColumn("Association")
                    .AddColumn("Current Control Value", c => c.RightAligned());

        foreach (var controller in controllers)
        {
            var associatedFan = fanByControllerId.GetValueOrDefault(controller.Id);
            var association = associatedFan is null ? "Not linked" : $"{associatedFan.Name} ({associatedFan.Id})";
            var currentControl = associatedFan?.CurrentSpeed is null ? "N/A" : $"{associatedFan.CurrentSpeed:F0} rpm";

            controllerTable.AddRow(
                        controller.Id,
                        controller.Name,
                        association,
                        currentControl);
        }

        return controllerTable;
    }

    private static IRenderable BuildSensorsTable(IReadOnlyCollection<TemperatureSensor> sensors)
    {
        if (sensors.Count == 0)
        {
            return new Markup("[yellow]No temperature sensors detected[/]");
        }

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
                        sensor.CurrentTemperature is null ? "N/A" : $"{sensor.CurrentTemperature:F1} °C");
        }

        return sensorTable;
    }

    private static IRenderable BuildCurvesTable(IReadOnlyCollection<FanCurve> curves)
    {
        if (curves.Count == 0)
        {
            return new Markup("[yellow]No fan curves configured[/]");
        }

        var curveTable = new Table()
                    .Border(TableBorder.Rounded)
                    .AddColumn("Curve ID", c => c.NoWrap())
                    .AddColumn("Fan")
                    .AddColumn("Sensor")
                    .AddColumn("Probe Interval", c => c.RightAligned())
                    .AddColumn("Sensor Temp", c => c.RightAligned())
                    .AddColumn("Target Speed", c => c.RightAligned())
                    .AddColumn("Points");

        foreach (var curve in curves)
        {
            var sensorTemperature = curve.Sensor.CurrentTemperature;
            var targetSpeed = ComputeTargetSpeed(curve, sensorTemperature);
            var points = string.Join(", ", curve.Points.Select(point => $"{point.TemperatureC:F1}°C→{point.Percentage}%"));

            curveTable.AddRow(
                        curve.Id.ToString("N"),
                        $"{curve.Fan.Name} ({curve.Fan.Id})",
                        $"{curve.Sensor.Name} ({curve.Sensor.Id})",
                        $"{curve.ProbeIntervalMs} ms",
                        sensorTemperature is null ? "N/A" : $"{sensorTemperature:F1} °C",
                        targetSpeed,
                        points);
        }

        return curveTable;
    }

    private static string ComputeTargetSpeed(FanCurve curve, float? currentTemperature)
    {
        if (currentTemperature is null)
        {
            return "N/A";
        }

        var points = curve.Points;
        if (points.Count == 1)
        {
            return $"{points[0].Percentage:F1}%";
        }

        if (currentTemperature <= points[0].TemperatureC)
        {
            return $"{points[0].Percentage:F1}%";
        }

        if (currentTemperature >= points[^1].TemperatureC)
        {
            return $"{points[^1].Percentage:F1}%";
        }

        for (var index = 1; index < points.Count; index++)
        {
            var upper = points[index];
            if (currentTemperature > upper.TemperatureC)
            {
                continue;
            }

            var lower = points[index - 1];
            var ratio = (currentTemperature.Value - lower.TemperatureC) / (upper.TemperatureC - lower.TemperatureC);
            var interpolated = lower.Percentage + ((upper.Percentage - lower.Percentage) * ratio);

            return $"{interpolated:F1}%";
        }

        return $"{points[^1].Percentage:F1}%";
    }
}
