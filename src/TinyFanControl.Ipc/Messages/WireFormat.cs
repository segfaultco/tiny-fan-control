namespace TinyFanControl.Ipc;

/// <summary>A part of a message, which reads its fields in the order it writes them.</summary>
internal interface IWireItem<TSelf> where TSelf : IWireItem<TSelf>
{
    static abstract TSelf Read(BinaryReader reader);

    void Write(BinaryWriter writer);
}

/// <summary>Encodings shared by several messages.</summary>
/// <remarks>Lists are written by index, because enumerating an interface allocates: for every list of a snapshot, every poll.</remarks>
internal static class WireFormat
{
    /// <summary>Reads a list's count, and gets the array to read its items into.</summary>
    /// <remarks>
    /// Each item takes at least a byte, so a count can't make a short message allocate a long list. Most lists of a snapshot
    /// are empty: no new array for each of them, every poll.
    /// </remarks>
    private static T[] ReadArray<T>(BinaryReader reader, string what)
    {
        var count = reader.ReadInt32();
        if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position)
        {
            throw new InvalidDataException($"Invalid {what} count.");
        }

        return count == 0 ? [] : new T[count];
    }

    public static T[] ReadList<T>(BinaryReader reader, string what) where T : IWireItem<T>
    {
        var values = ReadArray<T>(reader, what);
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = T.Read(reader);
        }

        return values;
    }

    public static void WriteList<T>(BinaryWriter writer, IReadOnlyList<T> values) where T : IWireItem<T>
    {
        writer.Write(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            values[i].Write(writer);
        }
    }

    public static string[] ReadStrings(BinaryReader reader)
    {
        var values = ReadArray<string>(reader, "string");
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadString();
        }

        return values;
    }

    public static void WriteStrings(BinaryWriter writer, IReadOnlyList<string> values)
    {
        writer.Write(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            writer.Write(values[i]);
        }
    }

    public static float[] ReadSingles(BinaryReader reader)
    {
        var values = ReadArray<float>(reader, "value");
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadSingle();
        }

        return values;
    }

    public static void WriteSingles(BinaryWriter writer, IReadOnlyList<float> values)
    {
        writer.Write(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            writer.Write(values[i]);
        }
    }

    public static int[] ReadInt32s(BinaryReader reader)
    {
        var values = ReadArray<int>(reader, "value");
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadInt32();
        }

        return values;
    }

    public static void WriteInt32s(BinaryWriter writer, IReadOnlyList<int> values)
    {
        writer.Write(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            writer.Write(values[i]);
        }
    }

    // Whatever is nullable is a presence flag, then the value when present.

    public static T? ReadNullable<T>(BinaryReader reader) where T : class, IWireItem<T> => reader.ReadBoolean() ? T.Read(reader) : null;

    public static void WriteNullable<T>(BinaryWriter writer, T? value) where T : class, IWireItem<T>
    {
        writer.Write(value is not null);
        value?.Write(writer);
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

    /// <summary>A list in which any value may be missing.</summary>
    public static float?[] ReadNullableSingles(BinaryReader reader)
    {
        var values = ReadArray<float?>(reader, "value");
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ReadNullableSingle(reader);
        }

        return values;
    }

    public static void WriteNullableSingles(BinaryWriter writer, IReadOnlyList<float?> values)
    {
        writer.Write(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            WriteNullableSingle(writer, values[i]);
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

    public static int[]? ReadNullableInt32s(BinaryReader reader) => reader.ReadBoolean() ? ReadInt32s(reader) : null;

    public static void WriteNullableInt32s(BinaryWriter writer, IReadOnlyList<int>? values)
    {
        writer.Write(values is not null);
        if (values is not null)
        {
            WriteInt32s(writer, values);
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
}
