using System.Collections.Generic;
using System.Linq;

namespace FanControl.WinUI3.Models;

public static class HardwareFormat
{
    public static string SpeedLabel(FanInfo fan)
    {
        var speed = fan.CurrentSpeed ?? fan.Curve.LastAppliedPercentage;
        return speed is { } value ? $"{value:F0}%" : "—";
    }

    public static string TemperatureLabel(SensorInfo sensor) =>
        sensor.TemperatureC is { } value ? $"{value:F0} °C" : "—";

    public static IReadOnlyList<HardwareItem> Fans(ControlState state) =>
        state.Fans.Select(fan => new HardwareItem(fan.Id, fan.Name, SpeedLabel(fan))).ToArray();

    public static IReadOnlyList<HardwareItem> Sensors(ControlState state) =>
        state.Sensors.Select(sensor => new HardwareItem(sensor.Id, sensor.Name, TemperatureLabel(sensor))).ToArray();

    public static string StatusLine(DataSourceKind source) => source switch
    {
        DataSourceKind.Checking => "Connecting…",
        DataSourceKind.Daemon => "Daemon online",
        _ => "Daemon offline — sample data",
    };
}
