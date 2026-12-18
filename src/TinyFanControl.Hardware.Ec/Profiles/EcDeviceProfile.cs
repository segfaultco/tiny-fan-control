using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Profiles;

/// <summary>
/// A fan profile this machine's user made: discovery found the fan's speed and temperatures from what the controller read
/// under load, and its control passed a test that wrote it. It is for this machine's model, while its firmware declares the
/// same embedded controller layout, and it can be shared for others to review (<c>tinyfancontrol discover --export</c>).
/// </summary>
/// <param name="Profile">The profile, with the levels the test measured.</param>
/// <param name="Manufacturer">The machine's maker.</param>
/// <param name="SystemFamily">The machine's model.</param>
/// <param name="Product">The machine's product number, for whoever reviews it.</param>
/// <param name="BiosVersion">The firmware it was made with, for whoever reviews it: a later one with the same layout fits too.</param>
/// <param name="Layout">The fingerprint of the embedded controller layout the firmware declared (<see cref="Firmware.EcFirmware.Layout"/>).</param>
/// <param name="Confirms">The built-in profile it turned out to be, as "id v1", or <see langword="null"/>.</param>
/// <param name="Evidence">What the reads under load found, one fact a line.</param>
/// <param name="Test">How the last test of its control went.</param>
/// <param name="Made">When it was made.</param>
public sealed record EcDeviceProfile(
    EcProfile Profile,
    string Manufacturer,
    string SystemFamily,
    string Product,
    string BiosVersion,
    string Layout,
    string? Confirms,
    IReadOnlyList<string> Evidence,
    string Test,
    DateTimeOffset Made)
{
    /// <summary>Whether it was made for this machine's model: its maker and family. The product number may differ.</summary>
    public bool IsFor(MachineIdentity machine) =>
        Manufacturer.Equals(machine.Manufacturer, StringComparison.OrdinalIgnoreCase) &&
        SystemFamily.Equals(machine.SystemFamily, StringComparison.OrdinalIgnoreCase);
}
