using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec;

/// <summary>
/// Gives the fan back to its firmware after the service stopped while something held it. Who holds the fan, and how it
/// comes back:
/// <list type="bullet">
/// <item><see cref="EcSession"/> drives it for the curves, under the backend's driven mark, only when the policy lets it
/// (<see cref="EcPolicy"/>); the app's guarded backend hands it back after a crash, through the session's own release.</item>
/// <item>A calibration test (<c>GuardedTest</c>) drives it for a few minutes at most, under <see cref="EcTestMark"/>, and
/// hands it back itself when it ends, fails or is cancelled. While its hand-back is unconfirmed the mark stays: the
/// session drives nothing, and no test or acceptance runs. When the service stops in between, this class hands the fan
/// back at the next start, where the policy says the mark's value hands it back.</item>
/// </list>
/// </summary>
public static class EcRecovery
{
    /// <summary>
    /// Hands the fan back to its firmware when a test was cut short, e.g. by a crash, as the mark next to the profile at
    /// <paramref name="profilePath"/> says. Call it at startup, before the backends open. Never throws.
    /// </summary>
    /// <returns>What it did, or <see langword="null"/> when no test was cut short.</returns>
    public static EcHandBack? HandBackAfterCrash(string profilePath) =>
        HandBackAfterCrash(profilePath, MachineIdentity.Current(), EcFirmware.OfThisMachine, PawnIoEmbeddedController.TryOpen, BuiltInProfiles.All);

    /// <param name="profilePath">Where <see cref="EcBackend"/> looks for the user's choice; the mark sits next to it.</param>
    /// <param name="machine">The machine; tests pass one.</param>
    /// <param name="firmware">Reads what the firmware declares; tests pass one.</param>
    /// <param name="open">Opens the embedded controller, or gives <see langword="null"/>; tests pass a fake.</param>
    /// <param name="profiles">The built-in profiles; tests pass validated ones.</param>
    /// <remarks>
    /// The mark only names a register and a value. It is acted on only when the firmware's own code hands the fan back
    /// with that value through that register, or a control validated for this machine does: otherwise the controller
    /// stays closed.
    /// </remarks>
    internal static EcHandBack? HandBackAfterCrash(
        string profilePath,
        MachineIdentity machine,
        Func<EcFirmware?> firmware,
        Func<byte, IEmbeddedController?> open,
        IReadOnlyList<IBuiltInProfile> profiles)
    {
        EcTestMark mark;
        try
        {
            mark = EcTestMark.NextTo(profilePath);
            if (!mark.IsSet)
                return null;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new EcHandBack(false, $"Whether a fan control test was cut short can't be told: {exception.Message}");
        }

        if (mark.Read() is not { } record)
            return new EcHandBack(false, $"A fan control test was cut short, but {mark.FilePath} can't be read, so its fan isn't handed back.");

        var what = $"register 0x{record.Register:X2} of the embedded controller";
        if (!EcPolicy.MayHandBack(machine, firmware(), profiles, record.Register, record.AutoValue))
            return new EcHandBack(false, $"A fan control test was cut short, but neither this machine's firmware nor a profile validated for it hands its fan back by writing 0x{record.AutoValue:X2} to {what}, as the mark in {mark.FilePath} asks, so the embedded controller stays closed.");

        try
        {
            using var controller = open(record.Register);
            if (controller is null)
                return new EcHandBack(false, $"A fan control test was cut short, but Windows can't reach the embedded controller to hand its fan back ({what}).");

            // Only the automatic value can be written: the hand-back takes the same allowlisted path as every other write.
            new EcControlWriter(controller, new EcFanControl(record.Register, record.AutoValue, FullValue: null, Levels: [])).Write(record.AutoValue);

            mark.Clear();
            return new EcHandBack(true, $"A fan control test was cut short: wrote 0x{record.AutoValue:X2} to {what}, which hands its fan back to the firmware.");
        }
        catch (Exception exception)
        {
            return new EcHandBack(false, $"A fan control test was cut short, and handing its fan back through {what} failed: {exception.Message}");
        }
    }
}

/// <summary>What <see cref="EcRecovery.HandBackAfterCrash(string)"/> did.</summary>
/// <param name="HandedBack">Whether the fan is back under its firmware's control.</param>
/// <param name="Message">What happened, for the log.</param>
public sealed record EcHandBack(bool HandedBack, string Message);
