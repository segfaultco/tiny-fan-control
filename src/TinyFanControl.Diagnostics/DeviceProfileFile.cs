namespace TinyFanControl.Diagnostics;

/// <summary>
/// The fan profile a user made for their machine with discovery, as the service keeps it in its data folder, so that it
/// can be shared for review into the profiles that ship. It holds the machine's model and firmware version, the registers
/// and what the reads and the test found: no serial number or name.
/// </summary>
public static class DeviceProfileFile
{
    /// <summary>The file's name in the service's data folder, as <c>EcDeviceProfileStore</c> saves it.</summary>
    public const string FileName = "ec-device-profile.json";

    /// <summary>A file on the desktop to export to, named for now.</summary>
    public static string NewPath() => Desktop.NewFile("profile", ".json");

    /// <summary>Whether this install has a device profile to export.</summary>
    public static bool Exists() => File.Exists(Path.Combine(DiagnosticsFolders.OfThisInstall().Service, FileName));

    /// <summary>Copies this install's device profile to <paramref name="path"/>, replacing a file there.</summary>
    /// <returns>Whether there was one to copy.</returns>
    public static bool Export(string path) => Export(DiagnosticsFolders.OfThisInstall(), path);

    internal static bool Export(DiagnosticsFolders folders, string path)
    {
        var source = Path.Combine(folders.Service, FileName);
        if (!File.Exists(source))
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.Copy(source, path, overwrite: true);
        return true;
    }
}
