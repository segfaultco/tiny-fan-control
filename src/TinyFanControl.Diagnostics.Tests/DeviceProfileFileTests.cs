using Xunit;

namespace TinyFanControl.Diagnostics.Tests;

public sealed class DeviceProfileFileTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    private DiagnosticsFolders Folders => new(Path.Combine(root, "Data"), Path.Combine(root, "App"));

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void Export_CopiesTheServicesDeviceProfile()
    {
        Directory.CreateDirectory(Folders.Service);
        File.WriteAllText(Path.Combine(Folders.Service, DeviceProfileFile.FileName), """{ "systemFamily": "ThinkPad X1 Carbon Gen 8" }""");
        var path = Path.Combine(root, "out", "profile.json");

        Assert.True(DeviceProfileFile.Export(Folders, path));

        Assert.Contains("ThinkPad X1 Carbon Gen 8", File.ReadAllText(path));
    }

    [Fact]
    public void Export_WritesNothingWithoutADeviceProfile()
    {
        var path = Path.Combine(root, "profile.json");

        Assert.False(DeviceProfileFile.Export(Folders, path));

        Assert.False(File.Exists(path));
    }
}
