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
internal sealed record EcDeviceProfile(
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

/// <summary>
/// The device's profile as a JSON file in the service's data folder, which only administrators can write to. Even so, the
/// policy checks it against the firmware before it grants anything (<see cref="EcPolicy"/>).
/// </summary>
internal sealed class EcDeviceProfileStore(string path)
{
    /// <summary>What the file is called; <c>TinyFanControl.Diagnostics</c> exports it by this name.</summary>
    public const string FileName = "ec-device-profile.json";

    public string Path { get; } = path;

    /// <summary>The store next to the user's choice at <paramref name="selectionPath"/>.</summary>
    public static EcDeviceProfileStore NextTo(string selectionPath) => new(JsonFile.NextTo(selectionPath, FileName));

    /// <summary>Gets the device's profile, or why there is none that can be used. No file is neither.</summary>
    public (EcDeviceProfile? Device, string? Problem) Load()
    {
        if (!JsonFile.TryRead(Path, EcJsonContext.Default.EcDeviceProfile, out var device))
            return (null, null);

        return device is { Profile: { } profile, Layout.Length: > 0 } && profile.Problem() is null
            ? (device, null)
            : (null, $"This device's fan profile in {Path} is incomplete or can't be read, and was ignored.");
    }

    /// <summary>Saves <paramref name="device"/>, replacing the one before only once it is written whole.</summary>
    public void Save(EcDeviceProfile device)
    {
        ArgumentNullException.ThrowIfNull(device);
        JsonFile.Write(Path, device, EcJsonContext.Default.EcDeviceProfile);
    }
}
