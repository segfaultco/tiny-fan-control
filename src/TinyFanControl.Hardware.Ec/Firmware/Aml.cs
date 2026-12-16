using System.Text;

namespace TinyFanControl.Hardware.Ec.Firmware;

/// <summary>A named register of the embedded controller, as the firmware's ACPI tables declare it.</summary>
/// <param name="Name">The field's four-character name, e.g. <c>HFSP</c>.</param>
/// <param name="Offset">The byte it starts in, counted from the start of the embedded controller's space.</param>
/// <param name="Bit">The bit it starts at in that byte, 0 for a field that starts on a byte.</param>
/// <param name="Width">How many bits it has.</param>
internal sealed record EcField(string Name, int Offset, int Bit, int Width);

/// <summary>The embedded controller's fields an ACPI table declares, by name. The first declaration of a name wins.</summary>
internal sealed class EcFieldMap
{
    private readonly Dictionary<string, EcField> byName;

    public EcFieldMap(IEnumerable<EcField> fields)
    {
        Fields = fields.ToArray();
        byName = new Dictionary<string, EcField>(StringComparer.Ordinal);
        foreach (var field in Fields)
            byName.TryAdd(field.Name, field);
    }

    public static EcFieldMap Empty { get; } = new([]);

    /// <summary>Gets every field, in the order the table declares them.</summary>
    public IReadOnlyList<EcField> Fields { get; }

    public EcField? this[string name] => byName.GetValueOrDefault(name);

    /// <summary>Tells whether a field called <paramref name="name"/> starts on byte <paramref name="offset"/> with <paramref name="width"/> bits.</summary>
    public bool Has(string name, int offset, int width) =>
        this[name] is { Bit: 0 } field && field.Offset == offset && field.Width == width;
}

/// <summary>
/// Reads what an ACPI table (AML, its compiled form) declares about the embedded controller. Written from the AML grammar
/// of the ACPI specification, section 20. Bounds are checked everywhere: a table it can't follow gives fewer fields, never
/// an exception.
/// </summary>
internal static partial class Aml
{
    private const int HeaderLength = 36;

    private const byte ExtOpPrefix = 0x5B;
    private const byte OpRegionOp = 0x80;
    private const byte FieldOp = 0x81;

    private const byte EmbeddedControlSpace = 0x03;

    private const byte RootChar = 0x5C;
    private const byte ParentPrefixChar = 0x5E;
    private const byte DualNamePrefix = 0x2E;
    private const byte MultiNamePrefix = 0x2F;
    private const byte NullName = 0x00;

    private const byte ReservedField = 0x00;
    private const byte AccessField = 0x01;
    private const byte ConnectField = 0x02;
    private const byte ExtendedAccessField = 0x03;

    /// <summary>
    /// Maps the fields of every operation region in the embedded controller's space. A region whose offset isn't a
    /// constant, or whose name another space also uses, is left out: its fields' offsets can't be told.
    /// </summary>
    public static EcFieldMap MapEmbeddedControllerFields(ReadOnlySpan<byte> table)
    {
        var regions = FindRegions(table);
        if (regions.Count == 0)
            return EcFieldMap.Empty;

        var fields = new List<EcField>();
        foreach (var list in FindFieldLists(table))
        {
            if (regions.GetValueOrDefault(LastSegment(list.Region)) is { } offset && list.FlagsAt < list.End)
                ReadFieldList(table[(list.FlagsAt + 1)..list.End], offset, fields);
        }

        return new EcFieldMap(fields);
    }

    /// <summary>A field list: the region it names, where its flags byte is, and where it ends.</summary>
    private readonly record struct FieldList(int Start, int End, string Region, int FlagsAt);

    /// <summary>Finds the field lists, in the order they come. A real one starts with its region's name; anything else
    /// only looked like one.</summary>
    private static List<FieldList> FindFieldLists(ReadOnlySpan<byte> table)
    {
        var lists = new List<FieldList>();
        for (var position = HeaderLength; position + 1 < table.Length; position++)
        {
            if (table[position] == ExtOpPrefix && table[position + 1] == FieldOp &&
                TryReadPkgLength(table, position + 2, out var length, out var listStart) &&
                position + 2 + length <= table.Length &&
                TryReadNameString(table, listStart, out var region, out var flagsAt) && region.Length > 0)
            {
                lists.Add(new FieldList(position, position + 2 + length, region, flagsAt));
            }
        }

        return lists;
    }

    /// <summary>Finds the operation regions by the last segment of their name: their offset in the embedded controller's
    /// space, or <see langword="null"/> when it can't be used.</summary>
    private static Dictionary<string, long?> FindRegions(ReadOnlySpan<byte> table)
    {
        var regions = new Dictionary<string, long?>(StringComparer.Ordinal);
        for (var position = HeaderLength; position + 1 < table.Length; position++)
        {
            if (table[position] != ExtOpPrefix || table[position + 1] != OpRegionOp)
                continue;

            if (!TryReadNameString(table, position + 2, out var name, out var spaceAt) || spaceAt >= table.Length || name.Length == 0)
                continue;

            var segment = LastSegment(name);
            var isEc = table[spaceAt] == EmbeddedControlSpace;
            long? offset = isEc && TryReadInteger(table, spaceAt + 1, out var value, out _) && value is >= 0 and <= 0xFF ? value : null;

            if (!regions.TryGetValue(segment, out var known))
            {
                regions[segment] = offset;
            }
            else if (known != offset)
            {
                // Two regions of this name that disagree: neither can be trusted.
                regions[segment] = null;
            }
        }

        return regions;
    }

    private static void ReadFieldList(ReadOnlySpan<byte> list, long regionOffset, List<EcField> fields)
    {
        long bit = regionOffset * 8;
        var position = 0;
        while (position < list.Length)
        {
            switch (list[position])
            {
                case ReservedField:
                    if (!TryReadPkgLength(list, position + 1, out var skipped, out position))
                        return;

                    bit += skipped;
                    break;

                case AccessField:
                    position += 3;
                    break;

                case ExtendedAccessField:
                    position += 4;
                    break;

                case ConnectField:
                    // Its length depends on what it connects to; nothing after it can be placed.
                    return;

                default:
                    if (!TryReadNameSeg(list, position, out var name) ||
                        !TryReadPkgLength(list, position + 4, out var width, out position))
                    {
                        return;
                    }

                    if (width > 0 && bit / 8 <= int.MaxValue)
                        fields.Add(new EcField(name, (int)(bit / 8), (int)(bit % 8), width));

                    bit += width;
                    break;
            }
        }
    }

    /// <summary>Reads a PkgLength: one to four bytes, the first saying how many follow.</summary>
    internal static bool TryReadPkgLength(ReadOnlySpan<byte> data, int position, out int length, out int next)
    {
        length = 0;
        next = position;
        if (position < 0 || position >= data.Length)
            return false;

        var lead = data[position];
        var following = lead >> 6;
        if (position + following >= data.Length)
            return false;

        if (following == 0)
        {
            length = lead & 0x3F;
        }
        else
        {
            length = lead & 0x0F;
            for (var index = 0; index < following; index++)
                length |= data[position + 1 + index] << (4 + 8 * index);
        }

        next = position + 1 + following;
        return length >= 0;
    }

    /// <summary>Reads a NameString: an optional root or parent prefix, then one segment, two, a counted number, or none.</summary>
    private static bool TryReadNameString(ReadOnlySpan<byte> data, int position, out string name, out int next)
    {
        name = string.Empty;
        next = position;
        var prefix = string.Empty;
        while (position < data.Length && data[position] is RootChar or ParentPrefixChar)
            prefix += (char)data[position++];

        if (position >= data.Length)
            return false;

        int segments;
        switch (data[position])
        {
            case NullName:
                name = prefix;
                next = position + 1;
                return true;

            case DualNamePrefix:
                segments = 2;
                position++;
                break;

            case MultiNamePrefix:
                if (position + 1 >= data.Length)
                    return false;

                segments = data[position + 1];
                position += 2;
                break;

            default:
                segments = 1;
                break;
        }

        var parts = new string[segments];
        for (var index = 0; index < segments; index++)
        {
            if (!TryReadNameSeg(data, position, out parts[index]))
                return false;

            position += 4;
        }

        name = prefix + string.Join('.', parts);
        next = position;
        return true;
    }

    /// <summary>Reads a NameSeg: a letter or underscore, then three letters, digits or underscores.</summary>
    private static bool TryReadNameSeg(ReadOnlySpan<byte> data, int position, out string segment)
    {
        segment = string.Empty;
        if (position < 0 || position + 4 > data.Length)
            return false;

        var chars = data.Slice(position, 4);
        if (!IsLeadChar(chars[0]) || !IsNameChar(chars[1]) || !IsNameChar(chars[2]) || !IsNameChar(chars[3]))
            return false;

        segment = Encoding.ASCII.GetString(chars);
        return true;
    }

    private static string LastSegment(string name)
    {
        var start = name.LastIndexOfAny(['.', '\\', '^']);
        return start < 0 ? name : name[(start + 1)..];
    }

    private static bool IsLeadChar(byte value) => value is (>= (byte)'A' and <= (byte)'Z') or (byte)'_';

    private static bool IsNameChar(byte value) => IsLeadChar(value) || value is >= (byte)'0' and <= (byte)'9';
}
