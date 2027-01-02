using System;
using System.Collections.Generic;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Models;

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
    public const float DefaultHysteresisC = SaveFanCurveMessage.DefaultTemperatureHysteresisC;
    public const int DefaultProbeIntervalMs = SaveFanCurveMessage.DefaultProbeIntervalMs;
    public const int MinimumProbeIntervalMs = SaveFanCurveMessage.MinimumProbeIntervalMs;
    public const int MaximumProbeIntervalMs = SaveFanCurveMessage.MaximumProbeIntervalMs;
    public const int MaxNameLength = SaveFanCurveMessage.MaxNameLength;
    public const int MaxPoints = SaveFanCurveMessage.MaxPoints;
}

/// <param name="TargetPercentage">What the curve gives at its last reading, or null while its fans are released.</param>
/// <param name="TargetTemperatureC">The reading the target was set at, which the hysteresis is measured from.</param>
public sealed record CurveInfo(string Id, FanCurve Curve, float? TargetPercentage, float? TargetTemperatureC);

/// <param name="Name">Full name; usually <paramref name="HardwareName"/> followed by the sensor's own name.</param>
/// <param name="Rpm">Measured speed; hardware fan sensors report RPM.</param>
/// <param name="Control">What drives the fan and its limits, or null when it can only be monitored.</param>
/// <param name="Mode">Whether the service drives the fan (Curve) or leaves it to its firmware (Auto).</param>
/// <param name="AppliedPercentage">The duty, boost or level percentage last set; null while the firmware runs the fan.</param>
/// <param name="AppliedLevel">The index in the control's levels last set, for a level fan.</param>
/// <param name="UploadedTable">The table the firmware runs, one output per firmware step, for a firmware-curve fan.</param>
/// <param name="RunningPercentage">What a degraded duty fan runs instead of <paramref name="AppliedPercentage"/>; null while it runs what it was set to.</param>
/// <param name="CurveId">The curve the service drives this fan with, or null when it leaves the fan alone.</param>
/// <param name="Recent">Measured speeds of the last 30 s, oldest first, null where none was read; empty when no curve has the fan.</param>
public sealed record FanInfo(
    string Id,
    string Name,
    string HardwareName,
    HardwareKindDto Kind,
    float? Rpm,
    FanControlDto? Control,
    FanModeDto Mode,
    float? AppliedPercentage,
    int? AppliedLevel,
    IReadOnlyList<int>? UploadedTable,
    float? RunningPercentage,
    string? CurveId,
    IReadOnlyList<float?>? Recent = null)
{
    /// <summary>False when nothing can drive the fan, so it can only be monitored.</summary>
    public bool IsControllable => Control is not null;
}

/// <param name="Name">Full name; usually <paramref name="HardwareName"/> followed by the sensor's own name.</param>
/// <param name="Recent">Readings of the last 30 s, oldest first, null where none was read; empty when no curve reads the sensor.</param>
public sealed record SensorInfo(
    string Id,
    string Name,
    string HardwareName,
    HardwareKindDto Kind,
    float? TemperatureC,
    IReadOnlyList<float?>? Recent = null);

/// <param name="Backends">Every hardware backend the service knows, and whether this machine has its hardware.</param>
/// <param name="Profiles">The firmware's thermal profiles, with the one it runs marked active.</param>
/// <param name="Error">Why the service is unreachable, when <paramref name="Connection"/> is Disconnected.</param>
/// <param name="IdentifiedFanId">The fan running at full speed to be identified, or null.</param>
/// <param name="Update">How the service keeps itself up to date, or null when it doesn't.</param>
/// <param name="Discovery">What looking for fan controls is doing, or null when the service can't look on this machine.</param>
/// <param name="HeaderCheck">What checking the fan headers is doing, or null when the service doesn't check them.</param>
/// <param name="Problem">What keeps the service from answering, when <paramref name="Connection"/> is Disconnected.</param>
public sealed record ControlState(
    IReadOnlyList<CurveInfo> Curves,
    IReadOnlyList<FanInfo> Fans,
    IReadOnlyList<SensorInfo> Sensors,
    IReadOnlyList<CurrentSnapshotMessage.BackendDto> Backends,
    IReadOnlyList<CurrentSnapshotMessage.ThermalProfileDto> Profiles,
    ConnectionStatus Connection,
    string? Error,
    string? IdentifiedFanId = null,
    UpdateStatusDto? Update = null,
    DiscoveryDto? Discovery = null,
    HeaderCheckDto? HeaderCheck = null,
    ServiceProblem? Problem = null)
{
    public static ControlState Initial { get; } = new([], [], [], [], [], ConnectionStatus.Connecting, null);
}

/// <summary>Names as the hardware reports them repeat the device in front of every sensor; lists show the rest.</summary>
public static class DeviceNames
{
    /// <summary>Names that only say what kind of device it is, so they need their hardware to mean anything.</summary>
    private static readonly string[] KindOnlyNames = ["Fan", "Pump", "Temperature"];

    /// <summary>
    /// "Nuvoton NCT6792D - Fan #2" from hardware "Nuvoton NCT6792D" becomes "Fan #2". A graphics card's lone "Fan"
    /// keeps its hardware instead: "NVIDIA GeForce RTX 4070 - Fan" becomes "NVIDIA GeForce RTX 4070 fan".
    /// </summary>
    public static string Short(string name, string hardwareName)
    {
        if (hardwareName.Length > 0 &&
            name.StartsWith(hardwareName, StringComparison.OrdinalIgnoreCase) &&
            name.AsSpan(hardwareName.Length).TrimStart(" -–:".AsSpan()) is { Length: > 0 } rest)
        {
            var shortName = rest.ToString();
            return Array.Exists(KindOnlyNames, kind => kind.Equals(shortName, StringComparison.OrdinalIgnoreCase))
                ? $"{hardwareName} {shortName.ToLowerInvariant()}"
                : shortName;
        }

        return name;
    }
}
