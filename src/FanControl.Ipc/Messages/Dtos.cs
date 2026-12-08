namespace FanControl.Ipc;

/// <summary>One curve point on the wire.</summary>
public sealed record CurvePointDto(float TemperatureC, int Percentage);

/// <summary>What a fan or sensor belongs to. Values match <c>FanControl.Core.Models.HardwareKind</c>.</summary>
public enum HardwareKindDto : byte
{
    Other = 0,
    Motherboard = 1,
    Cpu = 2,
    Gpu = 3,
    Cooler = 4,
    Storage = 5,
    Memory = 6,
}

/// <summary>How a fan is driven. Values match the kinds of <c>FanControl.Core.Models.FanController</c>.</summary>
public enum ControlKindDto : byte
{
    Duty = 0,
    Levels = 1,
    FirmwareCurve = 2,
    Boost = 3,
}

/// <summary>Whether the service drives a fan. Values match <c>FanControl.App.FanMode</c>.</summary>
public enum FanModeDto : byte
{
    Curve = 0,
    Auto = 1,
}

/// <summary>Values match <c>FanControl.Core.Hardware.ProbeResult</c>.</summary>
public enum ProbeResultDto : byte
{
    Supported = 0,
    Unsupported = 1,
    Experimental = 2,
    Failed = 3,
}

/// <summary>One of a level fan's discrete speeds.</summary>
public sealed record FanLevelDto(string Label, float Percent);

/// <summary>
/// What drives a fan, up to <see cref="MaxPercent"/>. A boost is over the firmware's own speed. A level fan has
/// <see cref="Levels"/>, slowest first. A firmware curve has one output per <see cref="FirmwareTemperaturesC"/> step, each
/// at least that step's <see cref="FirmwareMinPercents"/>. Lists that don't apply to the kind are empty.
/// </summary>
public sealed record FanControlDto(
    ControlKindDto Kind,
    float MaxPercent,
    IReadOnlyList<FanLevelDto> Levels,
    IReadOnlyList<float> FirmwareTemperaturesC,
    IReadOnlyList<int> FirmwareMinPercents);
