using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Firmware;

/// <summary>
/// What a machine's firmware tells about its embedded controller, read from its DSDT once: the fields it declares, the
/// fan controls its own code points to, the fields that may be read for evidence, and a fingerprint of the layout. The
/// policy, discovery and recovery all ask it, rather than each parsing the tables again.
/// </summary>
internal sealed class EcFirmware
{
    private static readonly Lock CurrentLock = new();
    private static EcFirmware? current;

    private EcFirmware(EcFieldMap fields, IReadOnlyList<ControlCandidate> controls, EcReadPlan readPlan)
    {
        Fields = fields;
        Controls = controls;
        ReadPlan = readPlan;
        Layout = LayoutOf(fields);
    }

    /// <summary>Gets the fields the firmware declares in the embedded controller.</summary>
    public EcFieldMap Fields { get; }

    /// <summary>Gets the bytes the firmware's code uses as a fan control might be, the strongest evidence first.</summary>
    public IReadOnlyList<ControlCandidate> Controls { get; }

    /// <summary>Gets the fields that firmware-assisted reads may touch.</summary>
    public EcReadPlan ReadPlan { get; }

    /// <summary>
    /// Gets a fingerprint of the layout: every field's name, offset, bit and width. A firmware update that keeps them keeps
    /// a device's profile; one that moves a field asks for discovery again.
    /// </summary>
    public string Layout { get; }

    public static EcFirmware Of(ReadOnlySpan<byte> dsdt)
    {
        var fields = Aml.MapEmbeddedControllerFields(dsdt);
        var uses = Aml.FindUses(dsdt, fields);
        var controls = ControlPatterns.Rank(uses.Constants);
        var readable = controls.Select(candidate => candidate.Field.Name).ToHashSet(StringComparer.Ordinal);
        return new EcFirmware(fields, controls, EcReadPlan.From(fields, uses.Stored, readable));
    }

    /// <summary>
    /// This machine's firmware, or <see langword="null"/> while Windows doesn't give its tables. The tables don't change
    /// until the machine restarts, so they are read and parsed once.
    /// </summary>
    public static EcFirmware? OfThisMachine()
    {
        lock (CurrentLock)
            return current ??= AcpiTables.Read("DSDT") is { } dsdt ? Of(dsdt) : null;
    }

    /// <summary>Whether it declares a field of <paramref name="width"/> bits that starts at <paramref name="register"/>.</summary>
    public bool Declares(byte register, int width) =>
        Fields.Fields.Any(field => field is { Bit: 0 } && field.Offset == register && field.Width == width);

    /// <summary>
    /// The control the firmware's own code hands a fan back through, by writing <paramref name="autoValue"/> to
    /// <paramref name="register"/>, or <see langword="null"/> when its code does no such thing.
    /// </summary>
    public ControlCandidate? HandsBackThrough(byte register, byte autoValue) =>
        Controls.FirstOrDefault(candidate => candidate.Control is { } control && control.Register == register && control.AutoValue == autoValue);

    internal static string LayoutOf(EcFieldMap fields)
    {
        var text = new StringBuilder();
        foreach (var field in fields.Fields.OrderBy(field => field.Offset).ThenBy(field => field.Bit).ThenBy(field => field.Name, StringComparer.Ordinal))
            text.Append(CultureInfo.InvariantCulture, $"{field.Name}@{field.Offset}.{field.Bit}/{field.Width}\n");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
