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
        try
        {
            return StoreFile.Read(SelectionLocation, PersistenceContext.Default.EcSelection) switch
            {
                null => (null, null),
                EcSelection { ProfileId.Length: > 0 } selection => (selection, null),
                EcSelection or Malformed => (null, $"The saved fan choice in {SelectionLocation} is empty, damaged or from an earlier version, and was ignored: it grants nothing."),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"The saved fan choice in {SelectionLocation} couldn't be opened, and grants nothing until it can: {exception.Message}");
        }
    }

    public void PersistSelection(EcSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        StoreFile.Write(SelectionLocation, selection, PersistenceContext.Default.EcSelection);
    }

    public (EcDeviceProfile? Device, string? Problem) RehydrateDeviceProfile()
    {
        try
        {
            return StoreFile.Read(DeviceProfileLocation, PersistenceContext.Default.EcDeviceProfile) switch
            {
                null => (null, null),
                EcDeviceProfile { Profile: { } profile } device when IsComplete(device) && profile.Problem() is null => (device, null),
                EcDeviceProfile or Malformed => (null, $"This device's fan profile in {DeviceProfileLocation} is incomplete or damaged, and was ignored."),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"This device's fan profile in {DeviceProfileLocation} couldn't be opened, and isn't used until it can: {exception.Message}");
        }
    }

    /// <summary>JSON's <c>null</c> gets past the constructor, which only asks that each value is there.</summary>
    private static bool IsComplete(EcDeviceProfile device) =>
        device is { Manufacturer: not null, SystemFamily: not null, Product: not null, BiosVersion: not null, Layout.Length: > 0, Evidence: not null, Test: not null };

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

    public EcTestMark? RehydrateTestMark()
    {
        try
        {
            return StoreFile.Read(TestMarkLocation, PersistenceContext.Default.EcTestMark) is EcTestMark mark ? mark : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void ClearTestMark() => File.Delete(TestMarkLocation);
}
