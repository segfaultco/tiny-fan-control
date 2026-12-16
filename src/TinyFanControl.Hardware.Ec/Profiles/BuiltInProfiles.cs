using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Profiles;

/// <summary>A machine family whose embedded controller a compiled profile knows: which machines, which registers, what
/// each means, and the values that may be written.</summary>
internal interface IBuiltInProfile
{
    /// <summary>What a saved choice and a test's mark name it by.</summary>
    string Id { get; }

    /// <summary>Goes up whenever its registers, values or validations change: a choice made for another version asks again.</summary>
    int Version { get; }

    /// <summary>The models and firmware it was verified on, and for what. Without one that covers the machine, the
    /// embedded controller stays closed.</summary>
    IReadOnlyList<EcValidation> Validations { get; }

    /// <summary>Whether the profile is for this machine's maker and family at all: if not, its tables needn't be read.</summary>
    bool MayFit(MachineIdentity machine);

    /// <summary>The profile for the machine, with what made it fit, or <see langword="null"/> when its firmware doesn't
    /// declare what the profile needs.</summary>
    (EcProfile Profile, string Evidence)? Match(MachineIdentity machine, EcFieldMap fields);
}

/// <summary>
/// The profiles compiled in, each matched by what the firmware declares rather than by a list of models, so that a
/// machine of the same family that nobody listed is found too. Another family is one more <see cref="IBuiltInProfile"/>,
/// listed here: the backend, the session and the clients stay as they are.
/// </summary>
internal static class BuiltInProfiles
{
    /// <summary>Every profile compiled in.</summary>
    public static IReadOnlyList<IBuiltInProfile> All { get; } = [ThinkPadProfile.Unvalidated];

    /// <summary>
    /// The first of <paramref name="profiles"/> that fits the machine and its embedded controller's fields, with what it
    /// made of them, or <see langword="null"/> when none does.
    /// </summary>
    public static (IBuiltInProfile BuiltIn, EcProfile Profile, string Evidence)? Match(
        IReadOnlyList<IBuiltInProfile> profiles, MachineIdentity machine, EcFieldMap fields)
    {
        foreach (var builtIn in profiles)
        {
            if (builtIn.MayFit(machine) && builtIn.Match(machine, fields) is ({ } profile, { } evidence))
                return (builtIn, profile, evidence);
        }

        return null;
    }
}
