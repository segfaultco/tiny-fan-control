using System.Collections.Generic;

namespace FanControl.WinUI3.Models;

public enum DataSourceKind
{
    Checking,
    Daemon,
    Mock,
}

public sealed record CurvePoint(double TemperatureC, int Percentage);

public sealed record FanCurve(
    string SensorId,
    IReadOnlyList<CurvePoint> Points,
    float TemperatureHysteresisC,
    int ProbeIntervalMs,
    float? LastAppliedPercentage);

public sealed record FanInfo(
    string Id,
    string Name,
    float? CurrentSpeed,
    FanCurve Curve,
    bool Attached);

public sealed record SensorInfo(string Id, string Name, float? TemperatureC);

public sealed record ControlState(
    IReadOnlyList<FanInfo> Fans,
    IReadOnlyList<SensorInfo> Sensors,
    DataSourceKind Source,
    string? Detail)
{
    public static ControlState Checking { get; } =
        new([], [], DataSourceKind.Checking, null);
}

/// <summary>Flat row used by lists that only show a name and a short reading.</summary>
public sealed record HardwareItem(string Id, string Name, string Summary);
