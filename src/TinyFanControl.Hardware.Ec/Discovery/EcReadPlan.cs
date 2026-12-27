using TinyFanControl.Hardware.Ec.Firmware;

namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>A field the firmware declares that may be read for evidence: a byte, or a little-endian 16-bit value.</summary>
/// <param name="Name">What the firmware calls it.</param>
/// <param name="Register">The byte it starts at.</param>
/// <param name="Width">8 or 16.</param>
internal sealed record EcPlannedField(string Name, byte Register, int Width);

/// <summary>A field left out of the reads, and why.</summary>
internal sealed record EcSkippedField(string Name, int Offset, string Reason);

/// <summary>
/// The embedded controller's registers that firmware-assisted reads may touch: only what the firmware's own tables declare,
/// and of that, only plain values. Built from the DSDT alone, without the controller.
/// </summary>
/// <remarks>
/// Left out, because a read there may be part of a handshake or mean nothing on its own:
/// <list type="bullet">
/// <item>bytes the firmware declares in more than one way, which are paged windows such as a battery's, whose page a
/// selector chooses;</item>
/// <item>bytes inside a field wider than 16 bits, such as an SMBus data block or a serial number;</item>
/// <item>fields the firmware's code stores into, such as commands, protocol bytes and page selectors, except a fan control
/// <see cref="ControlPatterns"/> recognizes, whose value tells whether the firmware drives the fan;</item>
/// <item>bytes holding only bit flags, and fields that don't start on a byte.</item>
/// </list>
/// Multi-byte fields are little-endian, as the ACPI specification lays the embedded controller's space out.
/// </remarks>
internal sealed record EcReadPlan(IReadOnlyList<EcPlannedField> Fields, IReadOnlyList<EcSkippedField> Skipped)
{
    private const int MaxReadWidth = 16;

    /// <summary>Gets how many register reads one pass over the plan takes.</summary>
    public int ReadsPerPass => Fields.Sum(planned => planned.Width / 8);

    /// <param name="fields">What the firmware declares.</param>
    /// <param name="written">The fields its code stores into.</param>
    /// <param name="controls">The written fields that may be a fan control, read all the same.</param>
    public static EcReadPlan From(EcFieldMap fields, IReadOnlySet<string> written, IReadOnlySet<string> controls)
    {
        var windows = OverlaidBytes(fields.Fields);
        var wide = fields.Fields
            .Where(field => field.Width > MaxReadWidth)
            .SelectMany(field => BytesOf(field))
            .ToHashSet();

        var planned = new List<EcPlannedField>();
        var skipped = new List<EcSkippedField>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields.Fields.OrderBy(field => field.Offset).ThenBy(field => field.Bit))
        {
            // Where two regions name a field alike, the name stands for the one declared first, as in EcFieldMap: planning
            // the other would record one register and test another.
            if (field != fields[field.Name] || !seen.Add(field.Name))
                continue;

            var reason = field switch
            {
                { Width: > MaxReadWidth } => "wider than 16 bits",
                { Bit: not 0 } or { Width: not (8 or 16) } => "bit flags",
                _ when field.Offset + field.Width / 8 > 0x100 => "past the last register",
                _ when BytesOf(field).Any(windows.Contains) => "a paged window, declared more than once",
                _ when BytesOf(field).Any(wide.Contains) => "inside a wider field",
                _ when written.Contains(field.Name) && !controls.Contains(field.Name) => "the firmware's code writes it",
                _ => null,
            };

            if (reason is null)
                planned.Add(new EcPlannedField(field.Name, (byte)field.Offset, field.Width));
            else
                skipped.Add(new EcSkippedField(field.Name, field.Offset, reason));
        }

        return new EcReadPlan(planned, skipped);
    }

    /// <summary>The bytes two fields declare over each other, bit for bit.</summary>
    private static HashSet<int> OverlaidBytes(IReadOnlyList<EcField> fields)
    {
        var owners = new Dictionary<long, EcField>();
        var overlaid = new HashSet<int>();
        foreach (var field in fields)
        {
            var start = field.Offset * 8L + field.Bit;
            for (var bit = start; bit < start + field.Width; bit++)
            {
                if (owners.TryGetValue(bit, out var owner) && owner != field)
                    overlaid.Add((int)(bit / 8));
                else
                    owners[bit] = field;
            }
        }

        return overlaid;
    }

    private static IEnumerable<int> BytesOf(EcField field)
    {
        var first = field.Offset + field.Bit / 8;
        var last = field.Offset + (field.Bit + field.Width - 1) / 8;
        return Enumerable.Range(first, last - first + 1);
    }
}
