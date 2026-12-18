using TinyFanControl.Hardware.Ec.Profiles;

namespace TinyFanControl.Hardware.Ec;

/// <summary>
/// What a test crash-recovery mark holds: the control register and the value that hands the fan back to the firmware.
/// </summary>
/// <param name="Register">The control's register.</param>
/// <param name="AutoValue">The value that hands the fan back to the firmware.</param>
public sealed record EcTestMark(byte Register, byte AutoValue);

/// <summary>
/// Persists the embedded controller's user opt-in selection, user-discovered device profile, and test crash-recovery mark.
/// </summary>
public interface IEcStore
{
    string SelectionLocation { get; }

    string DeviceProfileLocation { get; }

    string TestMarkLocation { get; }

    /// <summary>Gets the saved choice, or why there is none that can be used. No saved choice is neither.</summary>
    (EcSelection? Selection, string? Problem) RehydrateSelection();

    void PersistSelection(EcSelection selection);

    /// <summary>Gets the device's profile, or why there is none that can be used. No saved profile is neither.</summary>
    (EcDeviceProfile? Device, string? Problem) RehydrateDeviceProfile();

    void PersistDeviceProfile(EcDeviceProfile device);

    bool HasTestMark { get; }

    /// <summary>Records that a test may drive the fan from now on. Must not overwrite an existing mark.</summary>
    void PersistTestMark(EcTestMark mark);

    /// <summary>Gets what the mark holds, or <see langword="null"/> when it is missing or can't be read.</summary>
    EcTestMark? RehydrateTestMark();

    void ClearTestMark();
}
