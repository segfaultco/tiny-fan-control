namespace TinyFanControl.Diagnostics;

/// <summary>Where a file the user saves to share goes by default: their desktop, where they find it to send.</summary>
internal static class Desktop
{
    /// <summary>A new file on the desktop, named for what it holds and for now, e.g. <c>TinyFanControl-diagnostics-20261213-101500.zip</c>.</summary>
    public static string NewFile(string what, string extension) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        $"TinyFanControl-{what}-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
}
