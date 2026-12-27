using System.IO.Compression;
using System.Text.Json;
using TinyFanControl.CLI.Tests;
using TinyFanControl.Ipc;
using Xunit;

namespace TinyFanControl.Diagnostics.Tests;

/// <summary>Saves a real file: what it reads of Windows is this machine's own.</summary>
public sealed class DiagnosticsFileTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("tinyfancontrol-diagnostics-tests-").FullName;
    private readonly FakeDaemonClient service = new()
    {
        Snapshot = new(
            [],
            [],
            [],
            [new("sim:case", "Case", "Simulation", HardwareKindDto.Other, new FanControlDto(ControlKindDto.Duty, 100f, [], [], []), FanModeDto.Curve, float.NaN, null, null, null, null)],
            []),
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string ZipPath => Path.Combine(root, "diagnostics.zip");

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task HasWhatTheServiceAndWindowsSayAndTheSettings()
    {
        Write("Data/tinyfancontrol-state.json", "{ \"curves\": [] }");
        Write("App/machine.json", "{ \"kind\": \"Tower\" }");
        Write("Data/Dumps/TinyFanControl.Service.exe.1.dmp", "what was in memory");

        var saved = await SaveAsync(new());

        Assert.Equal(ZipPath, saved.Path);
        Assert.Equal(1, saved.DumpCount);
        var entries = await ReadAsync();
        Assert.Equal(
            ["app-data/machine.json", "events-application.txt", "events-system.txt", "machine.txt", "service-data/tinyfancontrol-state.json", "service.txt", "snapshot.json"],
            entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("{ \"curves\": [] }", entries["service-data/tinyfancontrol-state.json"]);
        Assert.Equal("What the service says.", entries["service.txt"]);
        Assert.Contains("sc queryex TinyFanControlService", entries["machine.txt"]);
        Assert.Contains("TinyFanControl.Service.exe.1.dmp", entries["machine.txt"]);

        // Read from Windows, not how that failed.
        Assert.All(["events-application.txt", "events-system.txt"], name => Assert.DoesNotContain("Exception:", entries[name].Split('\n')[0]));

        var fan = JsonDocument.Parse(entries["snapshot.json"]).RootElement.GetProperty("fans")[0];
        Assert.Equal("NaN", fan.GetProperty("currentSpeed").GetString());
        Assert.Equal("duty", fan.GetProperty("control").GetProperty("kind").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task HasWhatDiscoveryFoundAndTheProfileTheUserAccepted()
    {
        Write("Data/ec-profile.json", "{ \"name\": \"Accepted\" }");
        Write("Data/ec-test.driven", "{ \"register\": 47, \"autoValue\": 128 }");
        service.Snapshot = service.Snapshot with
        {
            Discovery = new DiscoveryDto(
                DiscoveryStateDto.Ready,
                null,
                [new DiscoveryCandidateDto(0, "Fan control at 0x2F.", "Validated for this model", "Test it.", ["The firmware writes 0x80 to it."], ["Runs the fan."], "Restart if it stays loud.", "The fan responded.", true)],
                ["No second fan."],
                new DiscoveryTestDto(0, true, "The fan followed.", [new DiscoveryLevelSpeedDto("full", 5200f)], true),
                0,
                null),
        };

        await SaveAsync(new());

        var entries = await ReadAsync();
        Assert.Equal("{ \"name\": \"Accepted\" }", entries["service-data/ec-profile.json"]);
        Assert.Contains("autoValue", entries["service-data/ec-test.driven"]);
        var discovery = JsonDocument.Parse(entries["snapshot.json"]).RootElement.GetProperty("discovery");
        Assert.Equal("ready", discovery.GetProperty("state").GetString(), ignoreCase: true);
        Assert.Equal("Fan control at 0x2F.", discovery.GetProperty("candidates")[0].GetProperty("summary").GetString());
        Assert.True(discovery.GetProperty("lastTest").GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task SaysWhyTheServiceDidNotAnswer()
    {
        service.Failure = new DaemonException("The TinyFanControl service isn't answering.");

        await SaveAsync(new(Recording: TimeSpan.FromMilliseconds(1)));

        var entries = await ReadAsync();
        Assert.Contains("isn't answering", entries["service.txt"]);
        Assert.Contains("isn't answering", entries["snapshot.json"]);
        Assert.Contains("isn\\u0027t answering", entries["recording.jsonl"]);
        Assert.Contains("sc queryex TinyFanControlService", entries["machine.txt"]);
    }

    [Fact]
    public async Task RecordsSnapshotsForAsLongAsAsked()
    {
        await SaveAsync(new(Recording: TimeSpan.FromSeconds(2.5)));

        var lines = (await ReadAsync())["recording.jsonl"].Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.Equal("sim:case", JsonDocument.Parse(line).RootElement.GetProperty("snapshot").GetProperty("fans")[0].GetProperty("id").GetString()));
    }

    [Fact]
    public async Task HasTheCrashDumpsOnlyWhenAsked()
    {
        Write("App/Dumps/TinyFanControl.WinUI3.exe.2.dmp", "what was in memory");

        await SaveAsync(new(IncludeDumps: true));

        Assert.Equal("what was in memory", (await ReadAsync())["dumps/TinyFanControl.WinUI3.exe.2.dmp"]);
    }

    [Fact]
    public async Task LeavesNoFileWhenItIsInterrupted()
    {
        using var interrupt = new CancellationTokenSource();
        service.OnRequest = _ => interrupt.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SaveAsync(new(), interrupt.Token));

        Assert.False(File.Exists(ZipPath));
    }

    [Fact]
    public async Task KeepsAnOldFileThatItCantReplace()
    {
        Write("diagnostics.zip", "an old one");

        // As a program does that reads the file and lets others delete it, but not write to it.
        using (new FileStream(ZipPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            await Assert.ThrowsAsync<IOException>(() => SaveAsync(new()));
        }

        Assert.Equal("an old one", await File.ReadAllTextAsync(ZipPath, Token));
    }

    private Task<SavedDiagnostics> SaveAsync(DiagnosticsOptions options, CancellationToken? cancellationToken = null) => DiagnosticsFile.SaveAsync(
        ZipPath,
        service,
        options,
        new DiagnosticsFolders(Path.Combine(root, "Data"), Path.Combine(root, "App")),
        cancellationToken ?? Token);

    private string Write(string name, string text)
    {
        var path = Path.GetFullPath(Path.Combine(root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<Dictionary<string, string>> ReadAsync()
    {
        var entries = new Dictionary<string, string>();
        using var zip = ZipFile.OpenRead(ZipPath);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            entries[entry.FullName] = await reader.ReadToEndAsync(Token);
        }

        return entries;
    }
}
