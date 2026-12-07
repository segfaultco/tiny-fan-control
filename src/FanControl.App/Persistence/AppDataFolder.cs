namespace FanControl.App.Persistence;

/// <summary>Where the app keeps its files: a folder in the application data of the user it runs as.</summary>
public static class AppDataFolder
{
    /// <summary>Gets the path of <paramref name="fileName"/> in the folder.</summary>
    public static string PathOf(string fileName) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "modern-fan-control", fileName);
}
