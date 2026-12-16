namespace TinyFanControl.Ipc;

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

    public static float? ReadNullableSingle(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadSingle() : null;

    public static void WriteNullableSingle(BinaryWriter writer, float? value)
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            writer.Write(present);
        }
    }

    /// <summary>A list in which any value may be missing.</summary>
    public static float?[] ReadNullableSingles(BinaryReader reader)
    {
        // Most sensors have no history: no new array for each of them, every poll.
        var count = ReadCount(reader, "value");
        if (count == 0) return [];

        var values = new float?[count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ReadNullableSingle(reader);
        }

        return values;
    }

    public static void WriteNullableSingles(BinaryWriter writer, IReadOnlyList<float?> values)
    {
        writer.Write(values.Count);
        foreach (var value in values)
        {
            WriteNullableSingle(writer, value);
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

    public static string? ReadNullableString(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    public static void WriteNullableString(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null)
        {
            writer.Write(value);
        }
    }

    public static DateTimeOffset? ReadNullableTime(BinaryReader reader) =>
        reader.ReadBoolean() ? DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64()) : null;

    public static void WriteNullableTime(BinaryWriter writer, DateTimeOffset? value)
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            writer.Write(present.ToUnixTimeMilliseconds());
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

    // The control is nullable: a fan that can only be monitored has none.

    public static FanControlDto? ReadNullableControl(BinaryReader reader)
    {
        if (!reader.ReadBoolean())
        {
            return null;
        }

        var kind = (ControlKindDto)reader.ReadByte();
        var maxPercent = reader.ReadSingle();
        var levels = ReadLevels(reader);
        var firmwareTemperaturesC = ReadSingles(reader);
        var firmwareMinPercents = ReadInt32s(reader);
        return new FanControlDto(kind, maxPercent, levels, firmwareTemperaturesC, firmwareMinPercents);
    }

    public static void WriteNullableControl(BinaryWriter writer, FanControlDto? control)
    {
        writer.Write(control is not null);
        if (control is { } present)
        {
            writer.Write((byte)present.Kind);
            writer.Write(present.MaxPercent);
            WriteLevels(writer, present.Levels);
            WriteSingles(writer, present.FirmwareTemperaturesC);
            WriteInt32s(writer, present.FirmwareMinPercents);
        }
    }

    // The update status is nullable: a service that doesn't update itself has none.

    public static UpdateStatusDto? ReadNullableUpdateStatus(BinaryReader reader)
    {
        if (!reader.ReadBoolean())
        {
            return null;
        }

        var phase = (UpdatePhaseDto)reader.ReadByte();
        var currentVersion = reader.ReadString();
        var availableVersion = ReadNullableString(reader);
        var percent = reader.ReadInt32();
        var automaticChecks = reader.ReadBoolean();
        var lastChecked = ReadNullableTime(reader);
        var checkError = ReadNullableString(reader);
        var installError = ReadNullableString(reader);
        var justUpdated = reader.ReadBoolean();
        return new UpdateStatusDto(phase, currentVersion, availableVersion, percent, automaticChecks, lastChecked, checkError, installError, justUpdated);
    }

    public static void WriteNullableUpdateStatus(BinaryWriter writer, UpdateStatusDto? status)
    {
        writer.Write(status is not null);
        if (status is { } present)
        {
            writer.Write((byte)present.Phase);
            writer.Write(present.CurrentVersion);
            WriteNullableString(writer, present.AvailableVersion);
            writer.Write(present.Percent);
            writer.Write(present.AutomaticChecks);
            WriteNullableTime(writer, present.LastChecked);
            WriteNullableString(writer, present.CheckError);
            WriteNullableString(writer, present.InstallError);
            writer.Write(present.JustUpdated);
        }
    }
}
