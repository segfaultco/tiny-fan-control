using Spectre.Console;
using Spectre.Console.Rendering;
using TinyFanControl.Ipc;

namespace TinyFanControl.CLI;

/// <summary>What the service reports, as the tables <c>list</c> shows.</summary>
/// <remarks>Cells are <see cref="Text"/>, not markup: device names and ids can have brackets in them.</remarks>
public static class Dashboard
{
    private static readonly Style Muted = new(Color.Grey);

    public static IRenderable Of(CurrentSnapshotMessage snapshot)
    {
        var sections = new List<IRenderable> { new Rule("[blue]TinyFanControl - Hardware List[/]").RuleStyle("grey") };

        Add("Fans", FansTable(snapshot.Fans));
        if (snapshot.Profiles.Count > 0)
        {
            Add("Thermal Profiles", ProfilesTable(snapshot.Profiles));
        }

        Add("Temperature Sensors", SensorsTable(snapshot.Sensors));
        Add("Fan Curves", CurvesTable(snapshot));
        Add("Backends", BackendsTable(snapshot.Backends));

        sections.Add(new Markup($"\n[grey]Total: {snapshot.Fans.Count} fans, {snapshot.Sensors.Count} sensors, {snapshot.FanCurves.Count} curves, {snapshot.Profiles.Count} thermal profiles[/]"));

        return new Rows(sections);

        void Add(string title, IRenderable content)
        {
            sections.Add(new Markup($"\n[yellow]{title}[/]\n"));
            sections.Add(content);
        }
    }

    private static IRenderable FansTable(IReadOnlyList<CurrentSnapshotMessage.FanDeviceDto> fans)
    {
        if (fans.Count == 0)
        {
            return new Markup("[yellow]No fans detected[/]");
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("ID", c => c.NoWrap())
            .AddColumn("Name")
            .AddColumn("Speed (RPM)", c => c.RightAligned())
            .AddColumn("Control")
            .AddColumn("Mode")
            .AddColumn("Output");

        foreach (var fan in fans)
        {
            table.AddRow(
                new Text(fan.Id),
                new Text(fan.Name),
                new Text(RpmText(fan.CurrentSpeed)),
                fan.Control is { } control ? new Text(ControlText(control)) : new Text("Monitor only", Muted),
                new Text(fan.Control is null ? string.Empty : fan.Mode.ToString()),
                new Text(OutputText(fan)));
        }

        return table;
    }

    /// <summary>Describes what drives a fan, and the range it can be driven over.</summary>
    private static string ControlText(FanControlDto control) => control.Kind switch
    {
        ControlKindDto.Duty => $"Duty up to {control.MaxPercent} %",
        ControlKindDto.Levels => "Levels: " + string.Join(" / ", control.Levels.Select(level => level.Label)),
        ControlKindDto.FirmwareCurve => $"Firmware curve, {control.FirmwareTemperaturesC.Count} steps {control.FirmwareTemperaturesC[0]}–{control.FirmwareTemperaturesC[^1]} °C",
        ControlKindDto.Boost => $"Boost up to {control.MaxPercent} %",
        _ => throw new InvalidDataException($"Unknown fan control kind '{control.Kind}'."),
    };

    /// <summary>Describes what a fan was last set to, and what it runs when that differs. "Auto" means nothing: its firmware runs it.</summary>
    private static string OutputText(CurrentSnapshotMessage.FanDeviceDto fan) => fan switch
    {
        { Control: null } => string.Empty,
        { UploadedTable: { } table } => "table " + string.Join(" ", table),
        { AppliedLevel: { } level } => fan.Control.Levels[level].Label,
        { AppliedPercentage: { } boost, Control.Kind: ControlKindDto.Boost } => $"+{boost:F0} %",
        { AppliedPercentage: { } duty, RunningPercentage: { } running } => $"{duty:F0} %, runs {running:F0} % (degraded)",
        { AppliedPercentage: { } duty } => $"{duty:F0} %",
        _ => "Auto",
    };

    private static IRenderable ProfilesTable(IReadOnlyList<CurrentSnapshotMessage.ThermalProfileDto> profiles)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Profile ID", c => c.NoWrap())
            .AddColumn("Name")
            .AddColumn("Active", c => c.Centered());

        foreach (var profile in profiles)
        {
            table.AddRow(
                new Text(profile.Id),
                new Text(profile.Name),
                new Text(profile.IsActive ? "●" : string.Empty, new Style(Color.Green)));
        }

        return table;
    }

    private static IRenderable SensorsTable(IReadOnlyList<CurrentSnapshotMessage.TemperatureSensorDto> sensors)
    {
        if (sensors.Count == 0)
        {
            return new Markup("[yellow]No temperature sensors detected[/]");
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("ID", c => c.NoWrap())
            .AddColumn("Name")
            .AddColumn("Temperature", c => c.RightAligned());

        foreach (var sensor in sensors)
        {
            table.AddRow(
                new Text(sensor.Id),
                new Text(sensor.Name),
                new Text(TemperatureText(sensor.CurrentTemperature)));
        }

        return table;
    }

    private static IRenderable CurvesTable(CurrentSnapshotMessage snapshot)
    {
        if (snapshot.FanCurves.Count == 0)
        {
            return new Markup("[yellow]No fan curves configured[/]");
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Curve ID", c => c.NoWrap())
            .AddColumn("Name")
            .AddColumn("Fans")
            .AddColumn("Sensor")
            .AddColumn("Probe Interval", c => c.RightAligned())
            .AddColumn("Sensor Temp", c => c.RightAligned())
            .AddColumn("Target %", c => c.RightAligned())
            .AddColumn("Points");

        foreach (var curve in snapshot.FanCurves)
        {
            var sensor = snapshot.FindSensor(curve.SensorId);

            table.AddRow(
                new Text(curve.Id),
                new Text(curve.Name),
                curve.FanIds.Count == 0
                    ? new Text("None", Muted)
                    : new Text(string.Join(", ", curve.FanIds.Select(id => NameAndId(snapshot.FindFan(id)?.Name, id)))),
                new Text(NameAndId(sensor?.Name, curve.SensorId)),
                new Text($"{curve.ProbeIntervalMs} ms"),
                new Text(TemperatureText(sensor?.CurrentTemperature)),
                new Text(curve.TargetPercentage is { } target ? $"{target:F2}%" : "N/A"),
                new Text(string.Join(", ", curve.Points.Select(point => $"{point.TemperatureC:F1}°C→{point.Percentage}%"))));
        }

        return table;
    }

    private static IRenderable BackendsTable(IReadOnlyList<CurrentSnapshotMessage.BackendDto> backends)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("ID", c => c.NoWrap())
            .AddColumn("Probe")
            .AddColumn("Reason");

        foreach (var backend in backends)
        {
            table.AddRow(
                new Text(backend.Id),
                new Text(backend.Probe.ToString(), backend.Probe switch
                {
                    ProbeResultDto.Supported => new Style(Color.Green),
                    ProbeResultDto.Failed => new Style(Color.Red),
                    _ => Muted,
                }),
                new Text(backend.Reason));
        }

        return table;
    }

    private static string NameAndId(string? name, string id) => name is null ? id : $"{name} ({id})";

    internal static string RpmText(float? rpm) => rpm is { } value ? $"{value:F0} rpm" : "N/A";

    private static string TemperatureText(float? temperatureC) => temperatureC is { } value ? $"{value:F1} °C" : "N/A";
}
