namespace TinyFanControl.Diagnostics;

/// <summary>Where the service and the app keep their files.</summary>
internal sealed record DiagnosticsFolders(string Service, string App)
{
    /// <summary>The name of the folder in each that the installer tells Windows to put crash dumps in.</summary>
    private const string DumpsFolder = "Dumps";

    /// <summary>Far larger than any file they write; a larger one isn't theirs.</summary>
    private const long MaxFileLength = 1024 * 1024;

    /// <summary>
    /// The installer puts the service's beside the folder this runs from. A service that a developer runs keeps its files
    /// elsewhere, and those are left out.
    /// </summary>
    public static DiagnosticsFolders OfThisInstall() => new(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Data")),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyFanControl"));

    /// <summary>The settings and state, and what each is called in the zip.</summary>
    public IEnumerable<(string Name, string Path)> Files() =>
        from folder in new[] { (Name: "service-data", Path: Service), (Name: "app-data", Path: App) }
        from file in FilesIn(folder.Path)
        where file.Length <= MaxFileLength
        select ($"{folder.Name}/{file.Name}", file.FullName);

    /// <summary>The crash dumps, newest first.</summary>
    public FileInfo[] Dumps() => new[] { Service, App }
        .SelectMany(folder => FilesIn(Path.Combine(folder, DumpsFolder)))
        .Where(file => file.Extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(file => file.LastWriteTimeUtc)
        .ToArray();

    private static FileInfo[] FilesIn(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).GetFiles();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
