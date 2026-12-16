using System.Globalization;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Lenovo;

/// <param name="Name">What the device is called.</param>
/// <param name="HasFanTable">Whether a fan table can be uploaded and handed back safely.</param>
internal sealed record LegionGoModel(string Name, bool HasFanTable)
{
    /// <summary>The first Legion Go BIOS that drops an uploaded table when a thermal mode is selected.</summary>
    private const int FirstBiosWithRelease = 29;

    /// <summary>Gets the model <paramref name="machine"/> is, or <see langword="null"/> when this backend doesn't know it.</summary>
    /// <remarks>
    /// The Legion Go S only gets readings and thermal modes: what its table's values mean, and how to hand its fan
    /// back, are unproven. The Legion Go 2 is said to ignore tables, so it is left out.
    /// </remarks>
    public static LegionGoModel? Of(MachineIdentity machine)
    {
        if (!machine.Manufacturer.Equals("LENOVO", StringComparison.OrdinalIgnoreCase))
            return null;

        return machine.Product.ToUpperInvariant() switch
        {
            "83E1" => new LegionGoModel("Legion Go", BiosNumber(machine.BiosVersion) >= FirstBiosWithRelease),
            "83L3" => new LegionGoModel("Legion Go S", HasFanTable: false),
            _ => null,
        };
    }

    /// <summary>Gets 39 from <c>N3CN39WW</c>, or 0 from a version in any other form.</summary>
    private static int BiosNumber(string version) =>
        version.Length >= 6 && int.TryParse(version.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : 0;
}
