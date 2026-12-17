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
internal sealed record EcSelection(string ProfileId, int ProfileVersion, string Manufacturer, string SystemFamily, string BiosVersion, bool Control)
{
    public static EcSelection For(EcSource.BuiltIn profile, MachineIdentity machine, bool control) =>
        new(profile.Id, profile.Version, machine.Manufacturer, machine.SystemFamily, machine.BiosVersion, control);

    /// <summary>Whether it was made for this profile's version, on this machine with this firmware.</summary>
    public bool Fits(EcSource.BuiltIn profile, MachineIdentity machine) => this == For(profile, machine, Control);
}

/// <summary>
/// The choice as a JSON file in the service's data folder, which only administrators can write to. A file from an earlier
/// version, which held a whole profile with its registers, isn't read: it is ignored, and says so.
/// </summary>
internal sealed class EcSelectionStore(string path)
{
    public string Path { get; } = path;

    /// <summary>Gets the saved choice, or why there is none that can be used. No file is neither.</summary>
    public (EcSelection? Selection, string? Problem) Load()
    {
        if (!JsonFile.TryRead(Path, EcJsonContext.Default.EcSelection, out var selection))
            return (null, null);

        return selection is { ProfileId.Length: > 0 }
            ? (selection, null)
            : (null, $"The saved fan choice in {Path} is empty, from an earlier version or can't be read, and was ignored: it grants nothing.");
    }

    /// <summary>Saves <paramref name="selection"/>, replacing the one before only once it is written whole.</summary>
    public void Save(EcSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        JsonFile.Write(Path, selection, EcJsonContext.Default.EcSelection);
    }
}
