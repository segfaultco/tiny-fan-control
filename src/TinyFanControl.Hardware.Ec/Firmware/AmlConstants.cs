using System.Buffers.Binary;

namespace TinyFanControl.Hardware.Ec.Firmware;

/// <summary>The constants the firmware's own code puts in a field of the embedded controller, or tests it against.</summary>
/// <param name="Field">The field.</param>
/// <param name="Written">Constants stored into it, e.g. <c>Store (0x80, HFSP)</c>.</param>
/// <param name="Compared">Constants it is compared with or masked by, e.g. <c>LEqual (HFSP, 0x40)</c>.</param>
internal sealed record EcFieldConstants(EcField Field, IReadOnlySet<long> Written, IReadOnlySet<long> Compared);

internal static partial class Aml
{
    private const byte StoreOp = 0x70;
    private const byte AndOp = 0x7B;
    private const byte LEqualOp = 0x93;
    private const byte LGreaterOp = 0x94;
    private const byte LLessOp = 0x95;

    /// <summary>Local0–Local7 are 0x60–0x67, Arg0–Arg6 0x68–0x6E.</summary>
    private const byte LocalOp = 0x60;
    private const byte LastArgOp = 0x6E;

    private const byte ZeroOp = 0x00;
    private const byte OneOp = 0x01;
    private const byte OnesOp = 0xFF;
    private const byte BytePrefix = 0x0A;
    private const byte WordPrefix = 0x0B;
    private const byte DWordPrefix = 0x0C;
    private const byte QWordPrefix = 0x0E;

    /// <summary>
    /// Finds, for each field of <paramref name="fields"/>, the integer constants the table's code stores into it and
    /// compares it with. A name is matched by its last segment, as the field lists name their fields. Only fields the code
    /// uses with a constant are in the result.
    /// </summary>
    /// <remarks>
    /// The table is scanned for the opcodes rather than parsed as a whole, so a byte sequence that only looks like a store
    /// could count; field lists, where that is likeliest, are skipped. Bounds are checked everywhere.
    /// </remarks>
    public static IReadOnlyDictionary<string, EcFieldConstants> FindConstantUses(ReadOnlySpan<byte> table, EcFieldMap fields)
    {
        var written = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        var compared = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        if (fields.Fields.Count == 0)
            return new Dictionary<string, EcFieldConstants>();

        var code = new CodeCursor(FindFieldLists(table));
        for (var position = HeaderLength; position < table.Length; position++)
        {
            if (code.InFieldList(position))
                continue;

            switch (table[position])
            {
                // Store (constant, field)
                case StoreOp when TryReadInteger(table, position + 1, out var value, out var targetAt) &&
                                  TryReadField(table, targetAt, fields, out var target):
                    Add(written, target, value);
                    break;

                // LEqual, LGreater, LLess or And with a field and a constant, either way round.
                case LEqualOp or LGreaterOp or LLessOp or AndOp:
                    if (TryReadField(table, position + 1, fields, out var left, out var rightAt) &&
                        TryReadInteger(table, rightAt, out var right, out _))
                    {
                        Add(compared, left, right);
                    }
                    else if (TryReadInteger(table, position + 1, out var first, out var secondAt) &&
                             TryReadField(table, secondAt, fields, out var second))
                    {
                        Add(compared, second, first);
                    }

                    break;
            }
        }

        return written.Keys.Union(compared.Keys)
            .Select(name => fields[name]!)
            .ToDictionary(
                field => field.Name,
                field => new EcFieldConstants(
                    field,
                    Masked(written.GetValueOrDefault(field.Name), field),
                    Masked(compared.GetValueOrDefault(field.Name), field)),
                StringComparer.Ordinal);
    }

    /// <summary>
    /// Finds the fields of <paramref name="fields"/> that the table's code stores anything into: a constant, a local, an
    /// argument or another name. Those are commands and selectors to the embedded controller, such as a battery page or an
    /// SMBus protocol byte, whose reading may be part of a handshake.
    /// </summary>
    /// <remarks>Scanned like <see cref="FindConstantUses"/>; a store whose source is an expression isn't recognized.</remarks>
    public static IReadOnlySet<string> FindStoreTargets(ReadOnlySpan<byte> table, EcFieldMap fields)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        if (fields.Fields.Count == 0)
            return targets;

        var code = new CodeCursor(FindFieldLists(table));
        for (var position = HeaderLength; position < table.Length; position++)
        {
            if (code.InFieldList(position))
                continue;

            if (table[position] == StoreOp &&
                TrySkipSimpleOperand(table, position + 1, out var targetAt) &&
                TryReadField(table, targetAt, fields, out var target))
            {
                targets.Add(target.Name);
            }
        }

        return targets;
    }

    /// <summary>
    /// Tells, for positions that only ever grow, whether each is in a field list, which a scan for code skips: the lists
    /// come in order, so one cursor is enough.
    /// </summary>
    private struct CodeCursor(List<FieldList> fieldLists)
    {
        private int next;

        public bool InFieldList(int position)
        {
            while (next < fieldLists.Count && fieldLists[next].End <= position)
                next++;

            return next < fieldLists.Count && position >= fieldLists[next].Start;
        }
    }

    /// <summary>Skips a constant, a local, an argument or a name, the operands a store's source usually is.</summary>
    private static bool TrySkipSimpleOperand(ReadOnlySpan<byte> table, int position, out int next)
    {
        next = position;
        if (position >= table.Length)
            return false;

        if (table[position] is >= LocalOp and <= LastArgOp)
        {
            next = position + 1;
            return true;
        }

        return TryReadInteger(table, position, out _, out next) ||
               (TryReadNameString(table, position, out var name, out next) && name.Length > 0);
    }

    private static void Add(Dictionary<string, HashSet<long>> uses, EcField field, long value)
    {
        if (!uses.TryGetValue(field.Name, out var values))
            uses[field.Name] = values = [];

        values.Add(value);
    }

    /// <summary>What a field keeps of each value: Ones is all ones, whatever its width.</summary>
    private static HashSet<long> Masked(HashSet<long>? values, EcField field)
    {
        var mask = field.Width >= 64 ? -1L : (1L << field.Width) - 1;
        return values is null ? [] : values.Select(value => value & mask).ToHashSet();
    }

    private static bool TryReadField(ReadOnlySpan<byte> table, int position, EcFieldMap fields, out EcField field) =>
        TryReadField(table, position, fields, out field, out _);

    private static bool TryReadField(ReadOnlySpan<byte> table, int position, EcFieldMap fields, out EcField field, out int next)
    {
        field = null!;
        next = position;
        if (position >= table.Length || !TryReadNameString(table, position, out var name, out next) || name.Length == 0)
            return false;

        field = fields[LastSegment(name)]!;
        return field is not null;
    }

    /// <summary>Reads an integer constant: Zero, One, Ones, or a byte, word, double word or quad word after its prefix.</summary>
    private static bool TryReadInteger(ReadOnlySpan<byte> data, int position, out long value, out int next)
    {
        value = 0;
        next = position;
        if (position >= data.Length)
            return false;

        var size = data[position] switch
        {
            ZeroOp or OneOp or OnesOp => 0,
            BytePrefix => 1,
            WordPrefix => 2,
            DWordPrefix => 4,
            QWordPrefix => 8,
            _ => -1,
        };
        if (size < 0 || position + 1 + size > data.Length)
            return false;

        var bytes = data.Slice(position + 1, size);
        value = data[position] switch
        {
            ZeroOp => 0,
            OneOp => 1,
            OnesOp => -1,
            BytePrefix => bytes[0],
            WordPrefix => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            DWordPrefix => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            _ => BinaryPrimitives.ReadInt64LittleEndian(bytes),
        };
        next = position + 1 + size;
        return true;
    }
}
