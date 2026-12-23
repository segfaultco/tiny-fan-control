namespace TinyFanControl.Ipc;

/// <summary>One curve point on the wire.</summary>
public sealed record CurvePointDto(float TemperatureC, int Percentage) : IWireItem<CurvePointDto>
{
    static CurvePointDto IWireItem<CurvePointDto>.Read(BinaryReader reader) => new(
        TemperatureC: reader.ReadSingle(),
        Percentage: reader.ReadInt32());

    void IWireItem<CurvePointDto>.Write(BinaryWriter writer)
    {
        writer.Write(TemperatureC);
        writer.Write(Percentage);
    }
}

/// <summary>What a fan or sensor belongs to. Values match <c>TinyFanControl.Core.Models.HardwareKind</c>.</summary>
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

/// <summary>How a fan is driven. Values match the kinds of <c>TinyFanControl.Core.Models.FanController</c>.</summary>
public enum ControlKindDto : byte
{
    Duty = 0,
    Levels = 1,
    FirmwareCurve = 2,
    Boost = 3,
}

/// <summary>Whether the service drives a fan. Values match <c>TinyFanControl.App.FanMode</c>.</summary>
public enum FanModeDto : byte
{
    Curve = 0,
    Auto = 1,
}

/// <summary>Values match <c>TinyFanControl.Core.Hardware.ProbeResult</c>.</summary>
public enum ProbeResultDto : byte
{
    Supported = 0,
    Unsupported = 1,
    Experimental = 2,
    Failed = 3,
}

/// <summary>What the service does about updates now. Values match <c>TinyFanControl.Update.UpdatePhase</c>.</summary>
public enum UpdatePhaseDto : byte
{
    Idle = 0,
    Checking = 1,
    Downloading = 2,

    /// <summary>About to replace every file: the app closes itself, and is opened again afterwards.</summary>
    Installing = 3,

    /// <summary>The service was started by an install, or after one, and waits to see how it went. The app can stay open.</summary>
    Finishing = 4,
}

/// <summary>One of a level fan's discrete speeds.</summary>
public sealed record FanLevelDto(string Label, float Percent) : IWireItem<FanLevelDto>
{
    static FanLevelDto IWireItem<FanLevelDto>.Read(BinaryReader reader) => new(
        Label: reader.ReadString(),
        Percent: reader.ReadSingle());

    void IWireItem<FanLevelDto>.Write(BinaryWriter writer)
    {
        writer.Write(Label);
        writer.Write(Percent);
    }
}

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
    IReadOnlyList<int> FirmwareMinPercents) : IWireItem<FanControlDto>
{
    static FanControlDto IWireItem<FanControlDto>.Read(BinaryReader reader) => new(
        Kind: (ControlKindDto)reader.ReadByte(),
        MaxPercent: reader.ReadSingle(),
        Levels: WireFormat.ReadList<FanLevelDto>(reader, "level"),
        FirmwareTemperaturesC: WireFormat.ReadSingles(reader),
        FirmwareMinPercents: WireFormat.ReadInt32s(reader));

    void IWireItem<FanControlDto>.Write(BinaryWriter writer)
    {
        writer.Write((byte)Kind);
        writer.Write(MaxPercent);
        WireFormat.WriteList(writer, Levels);
        WireFormat.WriteSingles(writer, FirmwareTemperaturesC);
        WireFormat.WriteInt32s(writer, FirmwareMinPercents);
    }
}

/// <summary>How the service keeps itself, the app and the command line up to date. A version is three numbers, e.g. 1.3.0.</summary>
/// <param name="CurrentVersion">The version that runs.</param>
/// <param name="AvailableVersion">The newer version that the last check found, or null.</param>
/// <param name="Percent">How much of it is downloaded, while <see cref="UpdatePhaseDto.Downloading"/>.</param>
/// <param name="AutomaticChecks">Whether the service looks for updates without being asked.</param>
/// <param name="LastChecked">When the last check that didn't fail was. Null when there was none since the service started.</param>
/// <param name="CheckError">Why the last check failed, for the user, or null when it didn't. Also one that nobody asked for, e.g. while offline.</param>
/// <param name="InstallError">Why the last install failed, or what it still needs, for the user. Null when there is nothing to say.</param>
/// <param name="JustUpdated">Whether the service has been updated to the version that runs, and hasn't been restarted since.</param>
public sealed record UpdateStatusDto(
    UpdatePhaseDto Phase,
    string CurrentVersion,
    string? AvailableVersion,
    int Percent,
    bool AutomaticChecks,
    DateTimeOffset? LastChecked,
    string? CheckError,
    string? InstallError,
    bool JustUpdated) : IWireItem<UpdateStatusDto>
{
    static UpdateStatusDto IWireItem<UpdateStatusDto>.Read(BinaryReader reader) => new(
        Phase: (UpdatePhaseDto)reader.ReadByte(),
        CurrentVersion: reader.ReadString(),
        AvailableVersion: WireFormat.ReadNullableString(reader),
        Percent: reader.ReadInt32(),
        AutomaticChecks: reader.ReadBoolean(),
        LastChecked: WireFormat.ReadNullableTime(reader),
        CheckError: WireFormat.ReadNullableString(reader),
        InstallError: WireFormat.ReadNullableString(reader),
        JustUpdated: reader.ReadBoolean());

    void IWireItem<UpdateStatusDto>.Write(BinaryWriter writer)
    {
        writer.Write((byte)Phase);
        writer.Write(CurrentVersion);
        WireFormat.WriteNullableString(writer, AvailableVersion);
        writer.Write(Percent);
        writer.Write(AutomaticChecks);
        WireFormat.WriteNullableTime(writer, LastChecked);
        WireFormat.WriteNullableString(writer, CheckError);
        WireFormat.WriteNullableString(writer, InstallError);
        writer.Write(JustUpdated);
    }
}
