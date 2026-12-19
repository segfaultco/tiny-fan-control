using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Storage;

namespace TinyFanControl.Persistence;

/// <summary>
/// Persists the embedded controller's opt-in selection, user-discovered device profile, and test crash-recovery mark
/// in the service's data folder.
/// </summary>
public sealed class EcStore : IEcStore
{
    /// <summary>What the device profile file is called; <c>TinyFanControl.Diagnostics</c> exports it by this name.</summary>
    public const string DeviceProfileFileName = "ec-device-profile.json";

    /// <summary>What the crash-recovery test mark file is called.</summary>
    public const string TestMarkFileName = "ec-test.driven";

    public EcStore(string selectionPath)
    {
        SelectionLocation = selectionPath;
        DeviceProfileLocation = StoreFile.NextTo(selectionPath, DeviceProfileFileName);
        TestMarkLocation = StoreFile.NextTo(selectionPath, TestMarkFileName);
    }

    public string SelectionLocation { get; }

    public string DeviceProfileLocation { get; }

    public string TestMarkLocation { get; }

    public (EcSelection? Selection, string? Problem) RehydrateSelection()
    {
        if (!StoreFile.TryRead(SelectionLocation, PersistenceContext.Default.EcSelection, out var selection))
            return (null, null);

        return selection is { ProfileId.Length: > 0 }
            ? (selection, null)
            : (null, $"The saved fan choice in {SelectionLocation} is empty, from an earlier version or can't be read, and was ignored: it grants nothing.");
    }

    public void PersistSelection(EcSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        StoreFile.Write(SelectionLocation, selection, PersistenceContext.Default.EcSelection);
    }

    public (EcDeviceProfile? Device, string? Problem) RehydrateDeviceProfile()
    {
        if (!StoreFile.TryRead(DeviceProfileLocation, PersistenceContext.Default.EcDeviceProfile, out var device))
            return (null, null);

        return device is { Profile: { } profile, Layout.Length: > 0 } && profile.Problem() is null
            ? (device, null)
            : (null, $"This device's fan profile in {DeviceProfileLocation} is incomplete or can't be read, and was ignored.");
    }

    public void PersistDeviceProfile(EcDeviceProfile device)
    {
        ArgumentNullException.ThrowIfNull(device);
        StoreFile.Write(DeviceProfileLocation, device, PersistenceContext.Default.EcDeviceProfile);
    }

    public bool HasTestMark => File.Exists(TestMarkLocation);

    public void PersistTestMark(EcTestMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        // Never overwrite the recovery information for a test that failed to restore firmware control.
        StoreFile.WriteNew(TestMarkLocation, mark, PersistenceContext.Default.EcTestMark);
    }

    public EcTestMark? RehydrateTestMark() =>
        StoreFile.TryRead(TestMarkLocation, PersistenceContext.Default.EcTestMark, out var mark) ? mark : null;

    public void ClearTestMark() => File.Delete(TestMarkLocation);
}
