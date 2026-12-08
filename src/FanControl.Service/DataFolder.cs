namespace FanControl.Service;

/// <summary>
/// Where the service keeps its files: the folder <c>FanControl:DataFolder</c> names, as the installer does, or one in the
/// application data of the user it runs as.
/// </summary>
internal static class DataFolder
{
    /// <summary>Gets the path of <paramref name="fileName"/> in the folder.</summary>
    public static string PathOf(IConfiguration configuration, string fileName) => Path.Combine(
        configuration["FanControl:DataFolder"]
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "modern-fan-control"),
        fileName);
}
