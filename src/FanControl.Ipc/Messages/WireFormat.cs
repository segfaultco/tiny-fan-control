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

/// <summary>Encodings shared by several messages.</summary>
internal static class WireFormat
{
    public static int ReadCount(BinaryReader reader, string what)
    {
        var count = reader.ReadInt32();
        if (count < 0)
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

    public static double? ReadNullableDouble(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadDouble() : null;

    public static void WriteNullableDouble(BinaryWriter writer, double? value)
    {
        writer.Write(value.HasValue);
        if (value is { } present)
        {
            writer.Write(present);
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
}
