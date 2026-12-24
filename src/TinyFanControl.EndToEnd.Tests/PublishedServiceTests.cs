using System.Diagnostics;
using System.IO.Compression;
using TinyFanControl.Ipc;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// The service and the command line as the MSI installs them, started straight from the installer's payload. The other
/// tests run on the JIT, which doesn't catch what Native AOT breaks. CI runs these on every change, without a sandbox.
/// </summary>
/// <remarks>
/// Explicit, because the installer has to be built first and the installed service stopped, which has the same pipe:
/// <code>dotnet test --project src/TinyFanControl.EndToEnd.Tests --filter-class '*PublishedServiceTests' --explicit only</code>
/// </remarks>
[Collection(nameof(Sandbox))] // whose tests build the MSI, which replaces the payload: never at the same time
public sealed class PublishedServiceTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly string[] Experimental = ["lenovo-wmi", "asus-atk", "dell-wmi", "framework-ec", "ec"];

    private readonly string data = Path.Combine(Path.GetTempPath(), $"tinyfancontrol-e2e-service-{Guid.NewGuid():N}");
    private readonly PipeDaemonClient client = new();
    private Process? service;

    public ValueTask InitializeAsync()
    {
        Assert.SkipWhen(
            Directory.EnumerateFiles(@"\\.\pipe\", ServicePipe.Name).Any(),
            "A TinyFanControl service is running, and has the pipe.");
        Assert.True(File.Exists(PayloadOf("Service", "TinyFanControl.Service.exe")), "Build the payload first: dotnet build src/TinyFanControl.Installer");
        Directory.CreateDirectory(data);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await KillServiceAsync();
        Directory.Delete(data, recursive: true);
    }

    [Fact(Explicit = true)]
    public async Task KilledServiceComesBackWithItsCurve()
    {
        const string simulated = "--TinyFanControl:Backends:sim:Enabled=true";
        StartService(simulated);
        var fresh = await WaitForAsync(snapshot => snapshot.Backends.Count > 0);
        Assert.Equal((5, 2, 0, 3), (fresh.Fans.Count, fresh.Sensors.Count, fresh.FanCurves.Count, fresh.Profiles.Count));

        await RunCliAsync("attach-curve", "--fan-id", "sim:case", "--sensor-id", "sim:cpu", "--points", "30:25,70:80");
        await RunCliAsync("thermal-profile", "--id", "sim:profile/quiet");
        Assert.Contains("Total: 5 fans, 2 sensors, 1 curves, 3 thermal profiles", await RunCliAsync("list"));

        await KillServiceAsync();
        StartService(simulated);
        var restarted = await WaitForAsync(snapshot => snapshot.FanCurves.Count > 0);
        Assert.Equal(["sim:case"], Assert.Single(restarted.FanCurves).FanIds);
    }

    /// <summary>Only on CI, whose machines have no fans: opening a real backend hands its fans back to their firmware.</summary>
    [Fact(Explicit = true)]
    public async Task RealBackendsProbeAndDescribeThemselves()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CI") == "true", "It would open this machine's real fans.");

        StartService([.. Experimental.Select(id => $"--TinyFanControl:Backends:{id}:Experimental=true")]);
        var snapshot = await WaitForAsync(snapshot => snapshot.Backends.Count > 0);
        Assert.Equal(["lhm", .. Experimental], snapshot.Backends.Select(backend => backend.Id));
        Assert.All(snapshot.Backends, backend => Assert.True(backend.Probe is ProbeResultDto.Supported or ProbeResultDto.Unsupported, backend.ToString()));

        await RunCliAsync("discover"); // reads the ACPI tables, not the embedded controller

        var zip = Path.Combine(data, "diagnostics.zip");
        await RunCliAsync("diagnostics", "--output", zip);
        using var archive = ZipFile.OpenRead(zip);
        using var reader = new StreamReader(archive.GetEntry("service.txt")!.Open());
        var report = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.All(snapshot.Backends, backend => Assert.Contains($"== {backend.Id}: {backend.Probe}.", report));
    }

    private void StartService(params string[] options)
    {
        service = Programs.Start(
            PayloadOf("Service", "TinyFanControl.Service.exe"),
            [$"--TinyFanControl:DataFolder={Path.Combine(data, "service")}", .. options]);
        service.OutputDataReceived += Log;
        service.ErrorDataReceived += Log;
        service.BeginOutputReadLine();
        service.BeginErrorReadLine();

        void Log(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is { } text)
                output.WriteLine(text);
        }
    }

    /// <summary>Without a warning, as in a crash.</summary>
    private async Task KillServiceAsync()
    {
        if (service is null)
            return;

        service.Kill(); // does nothing when it ended by itself
        await service.WaitForExitAsync();
        service.Dispose();
        service = null;
    }

    /// <summary>Waits for a snapshot that is <paramref name="ready"/>: the service can answer before it has opened the hardware.</summary>
    private async Task<CurrentSnapshotMessage> WaitForAsync(Func<CurrentSnapshotMessage, bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            Assert.False(service!.HasExited, "The service ended.");
            try
            {
                if (await client.GetSnapshotAsync(timeout.Token) is var snapshot && ready(snapshot))
                    return snapshot;
            }
            catch (DaemonException)
            {
                // It isn't listening yet.
            }

            await Task.Delay(500, timeout.Token);
        }
    }

    private async Task<string> RunCliAsync(params string[] args)
    {
        var (exitCode, printed) = await Programs.TryRunAsync(PayloadOf("Cli", "tinyfancontrol.exe"), args);
        output.WriteLine(printed);
        Assert.True(exitCode == 0, $"tinyfancontrol {string.Join(' ', args)} failed with {exitCode}: {printed}");
        return printed;
    }

    private static string PayloadOf(string folder, string program) =>
        Path.Combine(InstalledApp.RepositoryRoot(), "src", "TinyFanControl.Installer", "obj", "payload", folder, program);
}
