using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>
/// The built-in ThinkPad profile as it would be once validated on the machine of <see cref="FakeEc.ThinkPad"/>. Nothing
/// ships validated yet, so the tests of a path that reaches the controller pass one of these.
/// </summary>
internal static class Validated
{
    /// <summary>Validated for reading and driving the fan.</summary>
    public static IReadOnlyList<IBuiltInProfile> Control { get; } = For(control: true);

    /// <summary>Validated for reading the fan only.</summary>
    public static IReadOnlyList<IBuiltInProfile> MonitorOnly { get; } = For(control: false);

    /// <summary>Validated for reading and driving, but on another firmware than <see cref="FakeEc.ThinkPad"/>'s.</summary>
    public static IReadOnlyList<IBuiltInProfile> OtherFirmware { get; } =
        [new ThinkPadProfile([new EcValidation(FakeEc.ThinkPad.SystemFamily, ["N2WET99W (9.99 )"], Reads: true, Control: true)])];

    /// <summary>What the user saves by accepting the validated control on <paramref name="machine"/>.</summary>
    public static EcSelection OptIn(MachineIdentity? machine = null) => new(
        ThinkPadProfile.ProfileId, ThinkPadProfile.Unvalidated.Version, (machine ?? FakeEc.ThinkPad).Manufacturer,
        (machine ?? FakeEc.ThinkPad).SystemFamily, (machine ?? FakeEc.ThinkPad).BiosVersion, Control: true);

    /// <summary>The source a validated control comes from.</summary>
    public static EcSource.BuiltIn Source { get; } = new(ThinkPadProfile.ProfileId, ThinkPadProfile.Unvalidated.Version);

    private static IReadOnlyList<IBuiltInProfile> For(bool control) =>
        [new ThinkPadProfile([new EcValidation(FakeEc.ThinkPad.SystemFamily, [FakeEc.ThinkPad.BiosVersion], Reads: true, control)])];
}
