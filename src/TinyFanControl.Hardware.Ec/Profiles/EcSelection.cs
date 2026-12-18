using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Profiles;

/// <summary>
/// What the user chose for this machine's embedded controller: which built-in profile, for which machine and firmware,
/// and whether its fan may be driven. It names no register: it can't let the service do more than the profile's
/// validation does (<see cref="EcPolicy"/>).
/// </summary>
/// <param name="ProfileId">The built-in profile.</param>
/// <param name="ProfileVersion">Its version: a later version asks again.</param>
/// <param name="Manufacturer">The machine's maker, when chosen.</param>
/// <param name="SystemFamily">The machine's model, when chosen.</param>
/// <param name="BiosVersion">Its firmware, when chosen: an update asks again.</param>
/// <param name="Control">Whether the user opted in to let TinyFanControl drive the fan, after its control passed a test.</param>
public sealed record EcSelection(string ProfileId, int ProfileVersion, string Manufacturer, string SystemFamily, string BiosVersion, bool Control)
{
    internal static EcSelection For(EcSource.BuiltIn profile, MachineIdentity machine, bool control) =>
        new(profile.Id, profile.Version, machine.Manufacturer, machine.SystemFamily, machine.BiosVersion, control);

    /// <summary>Whether it was made for this profile's version, on this machine with this firmware.</summary>
    internal bool Fits(EcSource.BuiltIn profile, MachineIdentity machine) => this == For(profile, machine, Control);
}
