using System.Collections.Generic;

namespace FanControl.WinUI3.Models;

public enum ConnectionStatus
{
    Connecting,
    Connected,
    Disconnected,
}

public sealed record CurvePoint(double TemperatureC, int Percentage);

public sealed record FanCurve(string SensorId, IReadOnlyList<CurvePoint> Points, float HysteresisC, int ProbeIntervalMs)
{
    // Same defaults as FanControl.Core.Models.FanCurve.
    public const float DefaultHysteresisC = 1f;
    public const int DefaultProbeIntervalMs = 2000;
}

/// <param name="Rpm">Measured speed; hardware fan sensors report RPM.</param>
/// <param name="IsControllable">False when no speed controller is paired with the fan, so it can only be monitored.</param>
/// <param name="Curve">The curve the service runs for this fan, or null when the service leaves the fan alone.</param>
/// <param name="TargetPercentage">The duty the curve last applied.</param>
public sealed record FanInfo(
    string Id,
    string Name,
    float? Rpm,
    bool IsControllable,
    FanCurve? Curve,
    float? TargetPercentage);

public sealed record SensorInfo(string Id, string Name, float? TemperatureC);

/// <param name="Error">Why the service is unreachable, when <paramref name="Connection"/> is Disconnected.</param>
public sealed record ControlState(
    IReadOnlyList<FanInfo> Fans,
    IReadOnlyList<SensorInfo> Sensors,
    ConnectionStatus Connection,
    string? Error)
{
    public static ControlState Initial { get; } = new([], [], ConnectionStatus.Connecting, null);
}
