using FanControl.App;
using FanControl.App.Hardware;
using FanControl.Core.Hardware;
using FanControl.Core.Models;
using Spectre.Console;
using Spectre.Console.Rendering;
using System.CommandLine;

namespace FanControl.CLI.Commands;

public class ListCommand : Command
{
    private Option<bool> WatchOption { get; } = new("--watch")
    {
        Description = "Display live hardware data until interrupted (Ctrl+C)"
    };
    private Option<int?> IntervalOption { get; } = new("--interval")
    {
        Description = "Refresh interval in milliseconds for watch mode"
    };

    public ListCommand(IFanControlApp app) : base("list", "List all fans and temperature sensors")
    {
        Options.Add(WatchOption);
        Options.Add(IntervalOption);

        SetAction(async (result, cancellationToken) =>
                {
                    var watch = result.GetValue(WatchOption);
                    var intervalMs = result.GetValue(IntervalOption) ?? 1000;

                    if (intervalMs <= 0)
                    {
                        throw new ArgumentOutOfRangeException(nameof(intervalMs), "--interval must be greater than 0.");
                    }

                    await ExecuteAsync(app, watch, intervalMs, cancellationToken);
                });
    }

    private async Task ExecuteAsync(IFanControlApp app, bool watch, int intervalMs, CancellationToken cancellationToken)
    {
        if (watch)
        {
            await ExecuteWatchAsync(app, intervalMs, cancellationToken);
            return;
        }

        await app.RefreshAsync(cancellationToken);
        var dashboard = BuildDashboard(app);
        AnsiConsole.Write(dashboard);
    }

    private async Task ExecuteWatchAsync(IFanControlApp app, int intervalMs, CancellationToken cancellationToken)
    {
        await app.RefreshAsync(cancellationToken);

        await AnsiConsole
                      .Live(BuildDashboard(app))
                     .AutoClear(false)
                     .Overflow(VerticalOverflow.Ellipsis)
                     .Cropping(VerticalOverflowCropping.Top)
                     .StartAsync(async context =>
                     {
                         while (!cancellationToken.IsCancellationRequested)
                         {
                             cancellationToken.ThrowIfCancellationRequested();

                             await Task.Delay(intervalMs, cancellationToken).ConfigureAwait(false);
                             await app.RefreshAsync(cancellationToken).ConfigureAwait(false);

                             var dashboard = BuildDashboard(app);
                             context.UpdateTarget(dashboard);
                         }
                     });
    }

    private static IRenderable BuildDashboard(IFanControlApp app)
    {
        var sections = new List<IRenderable>
                        {
                                    new Rule("[blue]Fan Control - Hardware List[/]").RuleStyle("grey")
                        };

        sections.Add(new Markup("\n[yellow]Fans[/]\n"));
        sections.Add(BuildFansTable(app));

        sections.Add(new Markup("\n[yellow]Fan Controllers[/]\n"));
        sections.Add(BuildControllersTable(app.FanControllers, app.Fans));

        if (app.ThermalProfiles.Count > 0)
        {
            sections.Add(new Markup("\n[yellow]Thermal Profiles[/]\n"));
            sections.Add(BuildThermalProfilesTable(app.ThermalProfiles));
        }

        sections.Add(new Markup("\n[yellow]Temperature Sensors[/]\n"));
        sections.Add(BuildSensorsTable(app.TemperatureSensors));

        sections.Add(new Markup("\n[yellow]Fan Curves[/]\n"));
        sections.Add(BuildCurvesTable(app.FanCurves));

        sections.Add(new Markup("\n[yellow]Backends[/]\n"));
        sections.Add(BuildBackendsTable(app.Backends));

        var profileCount = app.ThermalProfiles.Sum(control => control.Profiles.Count);
        sections.Add(new Markup($"\n[grey]Total: {app.Fans.Count} fans, {app.FanControllers.Count} controllers, {app.TemperatureSensors.Count} sensors, {app.FanCurves.Count} curves, {profileCount} thermal profiles[/]"));

        return new Rows(sections.ToArray());
    }

    private static IRenderable BuildFansTable(IFanControlApp app)
    {
        if (app.Fans.Count == 0)
        {
            return new Markup("[yellow]No fans detected[/]");
        }

        var fanTable = new Table()
                    .Border(TableBorder.Rounded)
                    .AddColumn("ID", c => c.NoWrap())
                    .AddColumn("Name")
                    .AddColumn("Speed (RPM)", c => c.RightAligned())
                    .AddColumn("Control")
                    .AddColumn("Mode")
                    .AddColumn("Output");

        foreach (var fan in app.Fans)
        {
            fanTable.AddRow(
                        fan.Id,
                        fan.Name,
                        fan.CurrentSpeed is null ? "N/A" : $"{fan.CurrentSpeed:F0} rpm",
                        ControlText(fan.FanController),
                        fan.IsControllable ? app.GetFanMode(fan.Id).ToString() : string.Empty,
                        OutputText(fan.FanController));
        }

        return fanTable;
    }

    /// <summary>Describes what drives a fan, and the range it can be driven over.</summary>
    private static string ControlText(FanController? controller) => controller switch
    {
        null => "[grey]Monitor only[/]",
        DutyController duty => $"Duty {duty.MinPercent}–{duty.MaxPercent} %"
                    + (duty.StepPercent > 0 ? $" in {duty.StepPercent} % steps" : string.Empty),
        LevelController levels => "Levels: " + string.Join(" / ", levels.Levels.Select(level => Markup.Escape(level.Label))),
        FirmwareCurveController firmware => $"Firmware curve, {firmware.Shape.TemperaturesC.Count} steps {firmware.Shape.TemperaturesC[0]}–{firmware.Shape.TemperaturesC[^1]} °C",
        BoostController boost => $"Boost up to {boost.MaxBoostPercent} %",
        _ => throw new InvalidOperationException($"Unknown fan controller kind '{controller.GetType().Name}'."),
    };

    /// <summary>
    /// Describes what a controller was last set to. "Auto" means it holds no output: it was never acquired, or was
    /// released, so the firmware runs the fan.
    /// </summary>
    private static string OutputText(FanController? controller) => controller switch
    {
        null => string.Empty,
        DutyController duty => duty.Duty is float percent ? $"{percent:F0} %" : "Auto",
        LevelController levels => levels.Level is int index ? Markup.Escape(levels.Levels[index].Label) : "Auto",
        FirmwareCurveController firmware => firmware.UploadedTable is { } table ? "table " + string.Join(" ", table.Percentages) : "Auto",
        BoostController boost => boost.Boost is float boostPercent ? $"+{boostPercent:F0} %" : "Auto",
        _ => throw new InvalidOperationException($"Unknown fan controller kind '{controller.GetType().Name}'."),
    };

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
                    .AddColumn("Kind")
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
                        KindText(controller),
                        association,
                        currentControl);
        }

        return controllerTable;
    }

    private static string KindText(FanController controller) => controller switch
    {
        DutyController => "Duty",
        LevelController => "Levels",
        FirmwareCurveController => "Firmware curve",
        BoostController => "Boost",
        _ => throw new InvalidOperationException($"Unknown fan controller kind '{controller.GetType().Name}'."),
    };

    private static IRenderable BuildThermalProfilesTable(IReadOnlyCollection<ThermalProfileControl> controls)
    {
        var profileTable = new Table()
                    .Border(TableBorder.Rounded)
                    .AddColumn("Control")
                    .AddColumn("Profile ID", c => c.NoWrap())
                    .AddColumn("Name")
                    .AddColumn("Active", c => c.Centered());

        foreach (var control in controls)
        {
            foreach (var profile in control.Profiles)
            {
                var active = string.Equals(control.ActiveProfileId, profile.Id, StringComparison.OrdinalIgnoreCase);

                profileTable.AddRow(
                            Markup.Escape($"{control.Name} ({control.Id})"),
                            Markup.Escape(profile.Id),
                            Markup.Escape(profile.Name),
                            active ? "[green]●[/]" : string.Empty);
            }
        }

        return profileTable;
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
                    .AddColumn("Name")
                    .AddColumn("Fans")
                    .AddColumn("Sensor")
                    .AddColumn("Probe Interval", c => c.RightAligned())
                    .AddColumn("Sensor Temp", c => c.RightAligned())
                    .AddColumn("Target %", c => c.RightAligned())
                    .AddColumn("Points");

        foreach (var curve in curves)
        {
            var sensorTemperature = curve.Sensor.CurrentTemperature;
            var points = string.Join(", ", curve.Points.Select(point => $"{point.TemperatureC:F1}°C→{point.Percentage}%"));
            var targetPercentage = curve.TargetPercentage is null ? "N/A" : $"{curve.TargetPercentage:F2}%";

            curveTable.AddRow(
                        curve.Id.ToString("N"),
                        Markup.Escape(curve.Name),
                        curve.Fans.Count == 0 ? "[grey]None[/]" : Markup.Escape(string.Join(", ", curve.Fans.Select(fan => $"{fan.Name} ({fan.Id})"))),
                        $"{curve.Sensor.Name} ({curve.Sensor.Id})",
                        $"{curve.ProbeIntervalMs} ms",
                        sensorTemperature is null ? "N/A" : $"{sensorTemperature:F1} °C",
                        targetPercentage,
                        points);
        }

        return curveTable;
    }

    private static IRenderable BuildBackendsTable(IReadOnlyCollection<BackendStatus> backends)
    {
        var backendTable = new Table()
                    .Border(TableBorder.Rounded)
                    .AddColumn("ID", c => c.NoWrap())
                    .AddColumn("Probe")
                    .AddColumn("Reason");

        foreach (var backend in backends)
        {
            var color = backend.Probe.Result switch
            {
                ProbeResult.Supported => "green",
                ProbeResult.Failed => "red",
                _ => "grey",
            };

            backendTable.AddRow(
                        backend.Id,
                        $"[{color}]{backend.Probe.Result}[/]",
                        Markup.Escape(backend.Probe.Reason));
        }

        return backendTable;
    }
}
