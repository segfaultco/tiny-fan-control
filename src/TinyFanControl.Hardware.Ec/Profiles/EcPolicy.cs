using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Profiles;

/// <summary>
/// What someone verified on real hardware with a built-in profile, for one model and its firmware, through the ACPI EC
/// interface. Besides it, only the profile a user made on their own machine, through discovery's reads and a passed test,
/// lets the service reach the embedded controller (<see cref="EcDeviceProfile"/>): no other file, search result or option
/// does.
/// </summary>
/// <param name="SystemFamily">The model, as Windows names it, e.g. "ThinkPad X1 Carbon Gen 8".</param>
/// <param name="BiosVersions">The firmware it was verified with, exactly as Windows reports it.</param>
/// <param name="Reads">Whether the fan's speed and the temperatures read right: the fan may be monitored.</param>
/// <param name="Control">
/// Whether the levels, full speed and the hand-back to automatic were verified: the fan may be driven once the user opts in.
/// </param>
internal sealed record EcValidation(string SystemFamily, IReadOnlyList<string> BiosVersions, bool Reads, bool Control)
{
    public bool Covers(MachineIdentity machine) =>
        SystemFamily.Equals(machine.SystemFamily, StringComparison.OrdinalIgnoreCase) &&
        BiosVersions.Contains(machine.BiosVersion, StringComparer.Ordinal);
}

/// <summary>Where the profile the service may use comes from, which says how the user opts in to its control.</summary>
internal abstract record EcSource
{
    private EcSource()
    {
    }

    /// <summary>A built-in profile, validated for this model and firmware: a saved choice holds the opt-in.</summary>
    public sealed record BuiltIn(string Id, int Version) : EcSource
    {
        public override string ToString() => $"built-in profile '{Id}', version {Version}";
    }

    /// <summary>The profile the user made on this machine: saving it, after its test passed, was the opt-in.</summary>
    public sealed record Device(EcDeviceProfile Profile) : EcSource
    {
        public override string ToString() => $"this device's own profile, made {Profile.Made:yyyy-MM-dd}";
    }
}

/// <summary>What the service may do with this machine's embedded controller.</summary>
/// <param name="Profile">The profile: it has a control only where that control may be tested and driven.</param>
/// <param name="Source">Where the profile comes from.</param>
/// <param name="MayControl">Whether the fan may be driven: its control is validated and the user opted in.</param>
internal sealed record EcAuthority(EcProfile Profile, EcSource Source, bool MayControl)
{
    /// <summary>Whether the profile's control may be tested, and driven once the user opts in.</summary>
    public bool ControlValidated => Profile.Fan.Control is not null;

    /// <summary>What a session gets: the profile, without its control unless the fan may be driven.</summary>
    public EcProfile SessionProfile => MayControl ? Profile : Profile.WithControl(null);
}

/// <summary>
/// The one decision of what the service may do with the embedded controller, for startup, a search, a test, accepting a
/// control and recovery alike. It reads only what Windows already has (the machine's identity and its ACPI tables), never
/// the controller. A machine gets access through a built-in profile validated for its model and firmware, or through the
/// profile its user made with discovery, while its firmware still declares what that profile names.
/// </summary>
internal static class EcPolicy
{
    /// <param name="selection">What the user chose for this machine, or <see langword="null"/>.</param>
    /// <param name="device">The profile the user made for this machine, or <see langword="null"/>. A built-in profile whose
    /// control is validated here comes first.</param>
    /// <returns>What the service may do, or no authority and why there is none.</returns>
    public static (EcAuthority? Authority, string Reason) Authorize(
        MachineIdentity machine,
        EcFirmware? firmware,
        IReadOnlyList<IBuiltInProfile> profiles,
        EcSelection? selection,
        EcDeviceProfile? device)
    {
        var (builtIn, reason) = AuthorizeBuiltIn(machine, firmware, profiles, selection);
        if (device is null || builtIn is { ControlValidated: true })
            return (builtIn, reason);

        if (Unfit(device, machine, firmware) is { } unfit)
            return (builtIn, $"{unfit} {reason}");

        var confirms = device.Confirms is { } shipped ? $", confirms the built-in '{shipped}' profile" : "";
        return (new EcAuthority(device.Profile, new EcSource.Device(device), MayControl: true),
            $"{Made(device)}{confirms}; you chose to let TinyFanControl drive the fan.");
    }

    /// <summary>
    /// Why the profile the user made can't be used on this machine, or <see langword="null"/> when it can: it is for the
    /// same model, the firmware lays the embedded controller out as when it was made, declares its fan's speed and
    /// temperatures, and its own code hands the fan back through the profile's control, with every value the profile
    /// writes.
    /// </summary>
    public static string? Unfit(EcDeviceProfile device, MachineIdentity machine, EcFirmware? firmware)
    {
        var profile = device.Profile;
        var made = Made(device);
        if (!device.IsFor(machine))
            return $"{made}, is for another model, so it was left alone.";

        if (firmware is null)
            return $"{made}, can't be checked: Windows doesn't give this machine's ACPI tables.";

        if (firmware.Layout != device.Layout)
            return $"{made}, no longer fits: this firmware lays out the embedded controller differently. Look for fan controls again.";

        if (profile.Problem() is { } problem)
            return $"{made}, is incomplete ({problem}), so it was left alone.";

        if (profile.Fan.Control is not { } control)
            return $"{made}, has no fan control, so it was left alone.";

        var declared = firmware.Declares(profile.Fan.RpmRegister, profile.Fan.RpmWidth) &&
            profile.Temperatures.All(temperature => firmware.Declares(temperature.Register, 8));
        var handsBack = firmware.HandsBackThrough(control.Register, control.AutoValue) is { Control: { } found } &&
            control.AllowedValues.IsSubsetOf(found.AllowedValues);
        return declared && handsBack ? null : $"{made}, names registers this firmware doesn't declare for a fan, so it was left alone.";
    }

    /// <summary>
    /// Whether recovery may write <paramref name="autoValue"/> to <paramref name="register"/> to hand a fan back: the
    /// firmware's own code does so, or a control validated for this machine does.
    /// </summary>
    public static bool MayHandBack(MachineIdentity machine, EcFirmware? firmware, IReadOnlyList<IBuiltInProfile> profiles, byte register, byte autoValue)
    {
        if (firmware?.HandsBackThrough(register, autoValue) is not null)
            return true;

        var (authority, _) = AuthorizeBuiltIn(machine, firmware, profiles, selection: null);
        return authority?.Profile.Fan.Control is { } control && control.Register == register && control.AutoValue == autoValue;
    }

    private static string Made(EcDeviceProfile device) =>
        $"Your fan profile for this {device.SystemFamily}, made {device.Made:yyyy-MM-dd} with firmware {device.BiosVersion.Trim()}";

    private static (EcAuthority? Authority, string Reason) AuthorizeBuiltIn(
        MachineIdentity machine,
        EcFirmware? firmware,
        IReadOnlyList<IBuiltInProfile> profiles,
        EcSelection? selection)
    {
        if (!profiles.Any(profile => profile.MayFit(machine)))
            return (null, "No fan profile fits this machine: none is built in for its maker and family.");

        if (firmware is null)
            return (null, "Windows doesn't give this machine's ACPI tables, so its embedded controller can't be matched.");

        if (BuiltInProfiles.Match(profiles, machine, firmware.Fields) is not ({ } builtIn, { } profile, { } evidence))
            return (null, "No fan profile fits this machine: its firmware declares no embedded controller fan that this app knows.");

        var firmwareText = $"{machine.SystemFamily}, firmware {machine.BiosVersion}";
        if (builtIn.Validations.FirstOrDefault(validation => validation.Covers(machine)) is not { } validation)
            return (null, $"{evidence}. Not validated on a {firmwareText} yet, so the embedded controller stays closed.");

        if (!validation.Reads)
            return (null, $"{evidence}. Its readings aren't validated on a {firmwareText}, so the embedded controller stays closed.");

        var source = new EcSource.BuiltIn(builtIn.Id, builtIn.Version);
        if (!validation.Control || profile.Fan.Control is null)
            return (new EcAuthority(profile.WithControl(null), source, MayControl: false), $"{evidence}. Validated on a {firmwareText} for monitoring only.");

        var optedIn = selection is { Control: true } && selection.Fits(source, machine);
        var reason = optedIn
            ? $"{evidence}. Validated on a {firmwareText}; you chose to let TinyFanControl drive the fan."
            : $"{evidence}. Validated on a {firmwareText}; the fan is monitored until you test its control and choose to use it.";
        return (new EcAuthority(profile, source, optedIn), reason);
    }
}
