using System.Text;
using TinyFanControl.Hardware.Ec.Firmware;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>Builds small ACPI tables by the AML grammar, so that tests need no machine's firmware.</summary>
internal sealed class SyntheticAml
{
    private const int HeaderLength = 36;

    private readonly List<byte> body = [];

    /// <summary>What a backend, discovery or recovery reads of the firmware, from the table <paramref name="read"/> gives at the time.</summary>
    public static Func<EcFirmware?> Firmware(Func<byte[]?> read) => () => read() is { } table ? EcFirmware.Of(table) : null;

    /// <summary>A table laid out as a ThinkPad X1 Carbon Gen 8's declares its fan and temperatures.</summary>
    public static byte[] ThinkPad() => new SyntheticAml()
        .Region("ECOR", space: 0x03, offset: 0)
        .Field(
            "ECOR",
            (null, 0x2F * 8),
            ("HFSP", 8),
            (null, (0x78 - 0x30) * 8),
            ("TMP0", 8),
            ("TMP1", 8),
            ("TMP2", 8),
            (null, 8),
            ("TMP3", 8),
            ("TMP4", 8),
            ("TMP5", 8),
            (null, (0x84 - 0x7F) * 8),
            ("HSPD", 16))
        .Build();

    /// <summary>
    /// <see cref="ThinkPad"/>'s table with the code that drives its fan: it writes 0x80 (automatic), 0 and 7 to <c>HFSP</c>
    /// and tests it for 0x40 (full speed), as the X1 Carbon Gen 8's does.
    /// </summary>
    public static byte[] ThinkPadWithItsCode() => new SyntheticAml()
        .Region("ECOR", space: 0x03, offset: 0)
        .Field(
            "ECOR",
            (null, 0x2F * 8),
            ("HFSP", 8),
            (null, (0x78 - 0x30) * 8),
            ("TMP0", 8),
            ("TMP1", 8),
            ("TMP2", 8),
            (null, 8),
            ("TMP3", 8),
            ("TMP4", 8),
            ("TMP5", 8),
            (null, (0x84 - 0x7F) * 8),
            ("HSPD", 16))
        .Store(0x80, "HFSP")
        .Store(0, "HFSP")
        .Store(7, "HFSP")
        .Compare("HFSP", 0x40)
        .Build();

    /// <summary>Declares an operation region: <c>OperationRegion (name, space, offset, 0x100)</c>.</summary>
    public SyntheticAml Region(string name, byte space, byte offset)
    {
        body.AddRange([0x5B, 0x80]);
        body.AddRange(NameString(name));
        body.Add(space);
        body.AddRange([0x0A, offset]);
        body.AddRange([0x0B, 0x00, 0x01]);
        return this;
    }

    /// <summary>Declares a field list over a region: a name and its bits, or <see langword="null"/> and bits skipped.</summary>
    public SyntheticAml Field(string region, params (string? Name, int Bits)[] entries)
    {
        var list = new List<byte>();
        list.AddRange(NameString(region));
        list.Add(0x01);
        foreach (var (name, bits) in entries)
        {
            if (name is null)
                list.Add(0x00);
            else
                list.AddRange(Encoding.ASCII.GetBytes(name));

            list.AddRange(PkgLength(bits));
        }

        return Package(list);
    }

    /// <summary>Declares a field list of raw bytes after the region's name and flags, for elements other than names.</summary>
    public SyntheticAml FieldBytes(string region, params byte[] elements)
    {
        var list = new List<byte>();
        list.AddRange(NameString(region));
        list.Add(0x01);
        list.AddRange(elements);
        return Package(list);
    }

    /// <summary>Code that stores a constant into a name: <c>Store (value, target)</c>.</summary>
    public SyntheticAml Store(long value, string target)
    {
        body.Add(0x70);
        body.AddRange(Integer(value));
        body.AddRange(NameString(target));
        return this;
    }

    /// <summary>Code that compares a name with a constant: <c>LEqual (target, value)</c>, or with the constant first.</summary>
    public SyntheticAml Compare(string target, long value, bool constantFirst = false)
    {
        body.Add(0x93);
        if (constantFirst)
        {
            body.AddRange(Integer(value));
            body.AddRange(NameString(target));
        }
        else
        {
            body.AddRange(NameString(target));
            body.AddRange(Integer(value));
        }

        return this;
    }

    /// <summary>Encodes an integer as the smallest constant: Zero, One, Ones, or a prefixed byte, word or double word.</summary>
    public static byte[] Integer(long value) => value switch
    {
        0 => [0x00],
        1 => [0x01],
        -1 => [0xFF],
        <= 0xFF => [0x0A, (byte)value],
        <= 0xFFFF => [0x0B, (byte)value, (byte)(value >> 8)],
        _ => [0x0C, (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)],
    };

    public SyntheticAml Raw(params byte[] bytes)
    {
        body.AddRange(bytes);
        return this;
    }

    public byte[] Build()
    {
        var table = new byte[HeaderLength + body.Count];
        Encoding.ASCII.GetBytes("DSDT").CopyTo(table, 0);
        BitConverter.GetBytes(table.Length).CopyTo(table, 4);
        body.CopyTo(table, HeaderLength);
        return table;
    }

    /// <summary>Encodes a field's bits: the value alone, in one to four bytes.</summary>
    public static byte[] PkgLength(int value) => value switch
    {
        < 0x40 => [(byte)value],
        < 0x1000 => [(byte)(0x40 | (value & 0x0F)), (byte)(value >> 4)],
        < 0x100000 => [(byte)(0x80 | (value & 0x0F)), (byte)(value >> 4), (byte)(value >> 12)],
        _ => [(byte)(0xC0 | (value & 0x0F)), (byte)(value >> 4), (byte)(value >> 12), (byte)(value >> 20)],
    };

    /// <summary>A name, a dotted path, a path from the root (<c>\_SB.PCI0.ECOR</c>) or from a parent (<c>^EC.HFSP</c>).</summary>
    public static byte[] NameString(string path)
    {
        var bytes = new List<byte>();
        while (path.StartsWith('\\') || path.StartsWith('^'))
        {
            bytes.Add(path[0] == '\\' ? (byte)0x5C : (byte)0x5E);
            path = path[1..];
        }

        var segments = path.Split('.');
        if (segments.Length == 2)
            bytes.Add(0x2E);
        else if (segments.Length > 2)
            bytes.AddRange([0x2F, (byte)segments.Length]);

        foreach (var segment in segments)
            bytes.AddRange(Encoding.ASCII.GetBytes(segment.PadRight(4, '_')));

        return [.. bytes];
    }

    /// <summary>Adds a field op whose package length counts itself.</summary>
    private SyntheticAml Package(List<byte> content)
    {
        var lengthBytes = 1;
        while (PkgLength(content.Count + lengthBytes).Length != lengthBytes)
            lengthBytes++;

        body.AddRange([0x5B, 0x81]);
        body.AddRange(PkgLength(content.Count + lengthBytes));
        body.AddRange(content);
        return this;
    }
}
