using System;
using System.Collections.Generic;
using FanControl.Ipc;

namespace FanControl.WinUI3.Models;

public enum ConnectionStatus
{
    Connecting,
    Connected,
    Disconnected,
}

public sealed record CurvePoint(double TemperatureC, int Percentage)
{
    public static CurvePoint FromDto(CurvePointDto dto) => new(dto.TemperatureC, dto.Percentage);

    public CurvePointDto ToDto() => new((float)TemperatureC, Percentage);
}

/// <summary>What a curve does: the sensor it reads, its shape, and the fans it drives.</summary>
public sealed record FanCurve(
    string Name,
    string SensorId,
    IReadOnlyList<string> FanIds,
    IReadOnlyList<CurvePoint> Points,
    float HysteresisC,
    int ProbeIntervalMs)
{
    // Same defaults as FanControl.Core.Models.FanCurve.
    public const float DefaultHysteresisC = 1f;
    public const int DefaultProbeIntervalMs = 2000;
    public const int MaxNameLength = 64;
}

/// <param name="TargetPercentage">The duty the curve last applied to its fans.</param>
public sealed record CurveInfo(string Id, FanCurve Curve, float? TargetPercentage);

/// <param name="Name">Full name; usually <paramref name="HardwareName"/> followed by the sensor's own name.</param>
/// <param name="Rpm">Measured speed; hardware fan sensors report RPM.</param>
/// <param name="IsControllable">False when no speed controller is paired with the fan, so it can only be monitored.</param>
/// <param name="CurveId">The curve the service drives this fan with, or null when it leaves the fan alone.</param>
public sealed record FanInfo(
    string Id,
    string Name,
    string HardwareName,
    HardwareKindDto Kind,
    float? Rpm,
    bool IsControllable,
    string? CurveId);

/// <param name="Name">Full name; usually <paramref name="HardwareName"/> followed by the sensor's own name.</param>
public sealed record SensorInfo(string Id, string Name, string HardwareName, HardwareKindDto Kind, float? TemperatureC);

/// <param name="Error">Why the service is unreachable, when <paramref name="Connection"/> is Disconnected.</param>
public sealed record ControlState(
    IReadOnlyList<CurveInfo> Curves,
    IReadOnlyList<FanInfo> Fans,
    IReadOnlyList<SensorInfo> Sensors,
    ConnectionStatus Connection,
    string? Error)
{
    public static ControlState Initial { get; } = new([], [], [], ConnectionStatus.Connecting, null);
}

/// <summary>Names as the hardware reports them repeat the device in front of every sensor; lists show the rest.</summary>
public static class DeviceNames
{
    /// <summary>"Nuvoton NCT6792D - Fan #2" from hardware "Nuvoton NCT6792D" becomes "Fan #2".</summary>
    public static string Short(string name, string hardwareName)
    {
        if (hardwareName.Length > 0 &&
            name.StartsWith(hardwareName, StringComparison.OrdinalIgnoreCase) &&
            name.AsSpan(hardwareName.Length).TrimStart(" -–:".AsSpan()) is { Length: > 0 } rest)
        {
            return rest.ToString();
        }

        return name;
    }
}
