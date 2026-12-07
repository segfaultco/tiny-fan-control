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

/// <summary>Whether the service drives a fan. Values match <c>FanControl.App.Abstractions.FanMode</c>.</summary>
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
}

/// <summary>One of a level fan's discrete speeds.</summary>
public sealed record FanLevelDto(string Label, float Percent);

/// <summary>
/// What drives a fan, and its limits. Duty: MinPercent–MaxPercent in StepPercent steps (0 = any value). Boost: 0–MaxPercent
/// over the firmware's own speed. Levels: <see cref="Levels"/>, slowest first, Min/Max = the first and last level's
/// percent. FirmwareCurve: one output per <see cref="FirmwareTemperaturesC"/> step, from that step's
/// <see cref="FirmwareMinPercents"/> (MinPercent = the first, the lowest) to MaxPercent, read against
/// <see cref="FirmwareSensorId"/> when the firmware says which sensor it reads.
/// Lists that don't apply to the kind are empty.
/// </summary>
public sealed record FanControlDto(
    ControlKindDto Kind,
    float MinPercent,
    float MaxPercent,
    float StepPercent,
    IReadOnlyList<FanLevelDto> Levels,
    IReadOnlyList<float> FirmwareTemperaturesC,
    IReadOnlyList<int> FirmwareMinPercents,
    string? FirmwareSensorId);

/// <summary>Encodings shared by several messages.</summary>
internal static class WireFormat
{
    /// <remarks>Each item takes at least a byte, so a count can't make a short message allocate a long list.</remarks>
    public static int ReadCount(BinaryReader reader, string what)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException($"Invalid {what} count.");
        }

        return count;
    }

    public static string[] ReadStrings(BinaryReader reader)
    {
        var values = new string[ReadCount(reader, "string")];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadString();
        }

        return values;
    }

    public static void WriteStrings(BinaryWriter writer, IReadOnlyList<string> values)
    {
        writer.Write(values.Count);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    public static float[] ReadSingles(BinaryReader reader)
    {
        var values = new float[ReadCount(reader, "value")];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadSingle();
        }

        return values;
    }

    public static void WriteSingles(BinaryWriter writer, IReadOnlyList<float> values)
    {
        writer.Write(values.Count);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    public static int[] ReadInt32s(BinaryReader reader)
    {
        var values = new int[ReadCount(reader, "value")];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadInt32();
        }

        return values;
    }

    public static void WriteInt32s(BinaryWriter writer, IReadOnlyList<int> values)
    {
        writer.Write(values.Count);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    // A nullable value is a presence flag, then the value when present.

    public static string? ReadNullableString(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    public static void WriteNullableString(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is { } present)
        {
            writer.Write(present);
        }
    }

    public static float? ReadNullableSingle(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadSingle() : null;

    public static void WriteNullableSingle(BinaryWriter writer, float? value)
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            writer.Write(present);
        }
    }

    public static double? ReadNullableDouble(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadDouble() : null;

    public static void WriteNullableDouble(BinaryWriter writer, double? value)
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            writer.Write(present);
        }
    }

    public static int? ReadNullableInt32(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadInt32() : null;

    public static void WriteNullableInt32(BinaryWriter writer, int? value)
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            writer.Write(present);
        }
    }

    // A nullable list is a presence flag, then the list when present.

    public static int[]? ReadNullableInt32s(BinaryReader reader) => reader.ReadBoolean() ? ReadInt32s(reader) : null;

    public static void WriteNullableInt32s(BinaryWriter writer, IReadOnlyList<int>? values)
    {
        writer.Write(values is not null);
        if (values is { } present)
        {
            WriteInt32s(writer, present);
        }
    }

    public static CurvePointDto[] ReadPoints(BinaryReader reader)
    {
        var points = new CurvePointDto[ReadCount(reader, "point")];
        for (var i = 0; i < points.Length; i++)
        {
            var temperatureC = reader.ReadSingle();
            var percentage = reader.ReadInt32();
            points[i] = new CurvePointDto(temperatureC, percentage);
        }

        return points;
    }

    public static void WritePoints(BinaryWriter writer, IReadOnlyList<CurvePointDto> points)
    {
        writer.Write(points.Count);
        foreach (var point in points)
        {
            writer.Write(point.TemperatureC);
            writer.Write(point.Percentage);
        }
    }

    public static FanLevelDto[] ReadLevels(BinaryReader reader)
    {
        var levels = new FanLevelDto[ReadCount(reader, "level")];
        for (var i = 0; i < levels.Length; i++)
        {
            var label = reader.ReadString();
            var percent = reader.ReadSingle();
            levels[i] = new FanLevelDto(label, percent);
        }

        return levels;
    }

    public static void WriteLevels(BinaryWriter writer, IReadOnlyList<FanLevelDto> levels)
    {
        writer.Write(levels.Count);
        foreach (var level in levels)
        {
            writer.Write(level.Label);
            writer.Write(level.Percent);
        }
    }

    public static FanControlDto ReadControl(BinaryReader reader)
    {
        var kind = (ControlKindDto)reader.ReadByte();
        var minPercent = reader.ReadSingle();
        var maxPercent = reader.ReadSingle();
        var stepPercent = reader.ReadSingle();
        var levels = ReadLevels(reader);
        var firmwareTemperaturesC = ReadSingles(reader);
        var firmwareMinPercents = ReadInt32s(reader);
        var firmwareSensorId = ReadNullableString(reader);
        return new FanControlDto(kind, minPercent, maxPercent, stepPercent, levels, firmwareTemperaturesC, firmwareMinPercents, firmwareSensorId);
    }

    public static void WriteControl(BinaryWriter writer, FanControlDto control)
    {
        writer.Write((byte)control.Kind);
        writer.Write(control.MinPercent);
        writer.Write(control.MaxPercent);
        writer.Write(control.StepPercent);
        WriteLevels(writer, control.Levels);
        WriteSingles(writer, control.FirmwareTemperaturesC);
        WriteInt32s(writer, control.FirmwareMinPercents);
        WriteNullableString(writer, control.FirmwareSensorId);
    }

    // The control is nullable: a fan that can only be monitored has none.

    public static FanControlDto? ReadNullableControl(BinaryReader reader) => reader.ReadBoolean() ? ReadControl(reader) : null;

    public static void WriteNullableControl(BinaryWriter writer, FanControlDto? control)
    {
        writer.Write(control is not null);
        if (control is { } present)
        {
            WriteControl(writer, present);
        }
    }
}
