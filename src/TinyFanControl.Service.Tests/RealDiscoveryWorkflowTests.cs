using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.App.Persistence;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Service.Tests;

/// <summary>
/// The whole discovery workflow on this machine, live, as the service runs it, in a data folder of its own: search, test
/// (minutes of reads while the CPU works, then the guarded test that writes the control), accept, and the fan driven by a
/// curve without a restart, then handed back. It writes to the embedded controller, so it runs only with
/// <c>TINYFANCONTROL_EC_WRITE_TESTS=1</c>, from an elevated shell with PawnIO installed, and writes what happened to
/// <c>%TEMP%\tinyfancontrol-ec-workflow.txt</c>. The installed service is left alone.
/// </summary>
public sealed class RealDiscoveryWorkflowTests : IDisposable
{
    public const string OptInVariable = "TINYFANCONTROL_EC_WRITE_TESTS";

    private static readonly string ReportPath = Path.Combine(Path.GetTempPath(), "tinyfancontrol-ec-workflow.txt");
    private static readonly TimeSpan TestLimit = TimeSpan.FromMinutes(15);

    private readonly string folder = Path.Combine(Path.GetTempPath(), "tinyfancontrol-ec-workflow", Guid.NewGuid().ToString("N"));
    private readonly List<string> report = [];

    public RealDiscoveryWorkflowTests()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable(OptInVariable) == "1",
            $"Set {OptInVariable}=1, in an elevated shell, to test this machine's fan control. It writes to the embedded controller.");
        Directory.CreateDirectory(folder);
    }

    private string ProfilePath => Path.Combine(folder, HardwareBackends.EcProfileFile);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.WriteAllLines(ReportPath, report);

    [Fact]
    public async Task FindsTestsAndDrivesThisMachinesFanWithoutARestart()
    {
        var machine = MachineIdentity.Current();
        Log($"{machine.Manufacturer} {machine.SystemFamily} ({machine.Product}), firmware {machine.BiosVersion}; data in {folder}");

        var ec = new EcBackend(new ExperimentalOptions(), Path.Combine(folder, "ec.driven"), ProfilePath);
        var runtime = new HardwareRuntime([new LhmBackend(new LhmOptions(), NullLogger.Instance), ec]);
        using var app = new TinyFanControlApp(runtime, new TinyFanControlAppPersister(Path.Combine(folder, "state.json")), discovery: new EcDiscovery(ProfilePath));
        try
        {
            await app.InitAsync(Token);
            Assert.DoesNotContain(app.Fans, fan => fan.Id.StartsWith("ec:", StringComparison.Ordinal));
            Log("Before: " + string.Join("; ", app.Backends.Select(backend => $"{backend.Id}: {backend.Probe}")));

            await app.StartDiscoveryAsync(Token);
            var found = await UntilAsync(app, DiscoveryState.Discovering, TimeSpan.FromMinutes(1));
            foreach (var note in found.Notes)
                Log("Note: " + note);
            foreach (var candidate in found.Candidates)
                Log($"Candidate {candidate.Index}: {candidate.Summary} ({candidate.Kind})");
            var chosen = found.Candidates.First();

            await app.TestDiscoveryCandidateAsync(chosen.Index, Token);
            var tested = await UntilAsync(app, DiscoveryState.Testing, TestLimit);
            var outcome = Assert.IsType<DiscoveryTestOutcome>(tested.LastTest);
            Log($"Test: passed {outcome.Passed}, handed back {outcome.HandedBack}: {outcome.Summary}");
            foreach (var level in outcome.Levels)
                Log($"  {level.Label}: {level.Rpm?.ToString("F0") ?? "N/A"} rpm");
            Assert.Null(tested.Error);
            Assert.True(outcome.HandedBack);
            Assert.True(outcome.Passed);

            await app.AcceptDiscoveryCandidateAsync(chosen.Index, Token);
            Log("Saved: " + File.ReadAllText(Path.Combine(folder, EcDeviceProfileStore.FileName)));
            var saved = EcDeviceProfileStore.NextTo(ProfilePath).Load().Device!.Profile;
            Assert.NotEmpty(saved.Temperatures);
            Assert.True(saved.Fan.Control!.Levels.Count >= 3, $"Only {saved.Fan.Control.Levels.Count} levels were told apart.");
            var fan = Assert.Single(app.Fans, fan => fan.Id.StartsWith("ec:", StringComparison.Ordinal));
            Assert.True(fan.IsControllable);
            Log("After: " + string.Join("; ", app.Backends.Select(backend => $"{backend.Id}: {backend.Probe}")));

            // Searched again, the profile just made is offered as this device's own, to test again.
            await app.StartDiscoveryAsync(Token);
            var again = await UntilAsync(app, DiscoveryState.Discovering, TimeSpan.FromMinutes(1));
            var own = Assert.Single(again.Candidates);
            Log($"Searched again: {own.Summary} ({own.Kind})");
            Assert.Equal("Your fan profile", own.Kind);

            await DriveAsync(app, fan.Id, 100, "full on its curve");
            await DriveAsync(app, fan.Id, 20, "low on its curve");

            await app.SetFanModeAsync(fan.Id, FanMode.Auto, Token);
            await Task.Delay(TimeSpan.FromSeconds(8), Token);
            await app.RefreshAsync(Token);
            Log($"Left to its firmware: {fan.CurrentSpeed?.ToString("F0") ?? "N/A"} rpm");
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            if (EcRecovery.HandBackAfterCrash(ProfilePath) is { } handBack)
                Log($"Recovery: handed back {handBack.HandedBack}: {handBack.Message}");
        }

        var (device, problem) = EcDeviceProfileStore.NextTo(ProfilePath).Load();
        Assert.Null(problem);
        var control = device!.Profile.Fan.Control!;
        using var controller = PawnIoEmbeddedController.TryOpen(control.Register);
        var value = controller!.Read(control.Register);
        Log($"After stopping, 0x{control.Register:X2} reads 0x{value:X2} (automatic 0x{control.AutoValue:X2})");
        Assert.Equal(control.AutoValue, value);
    }

    /// <summary>
    /// Runs the fan at <paramref name="percent"/> through a flat curve, applied every second as the service's loop does: a
    /// level fan steps down only after it held its level for a while.
    /// </summary>
    private async Task DriveAsync(TinyFanControlApp app, string fanId, int percent, string what)
    {
        var sensor = app.TemperatureSensors.First();
        await app.SaveFanCurveAsync(new FanCurveDefinition(null, "Live", sensor.Id, [fanId], [(0f, percent), (120f, percent)]), Token);
        for (var second = 0; second < 20; second++)
        {
            await app.RefreshAsync(Token);
            await app.ApplyCurvesAsync(Token);
            await Task.Delay(TimeSpan.FromSeconds(1), Token);
        }

        await app.RefreshAsync(Token);

        var fan = app.Fans.Single(fan => fan.Id == fanId);
        Log($"{percent} % ({what}): {fan.CurrentSpeed?.ToString("F0") ?? "N/A"} rpm, mode {app.GetFanMode(fanId)}");
        foreach (var curve in app.FanCurves.ToArray())
            await app.DeleteFanCurveAsync(curve.Id, Token);
    }

    /// <summary>
    /// Waits while discovery is <paramref name="running"/>, logging each step, and gives what it ended with. It reads
    /// every sensor each second meanwhile, as the service does while discovery runs.
    /// </summary>
    private async Task<DiscoveryStatus> UntilAsync(TinyFanControlApp app, DiscoveryState running, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        string? shown = null;
        while (app.Discovery!.State == running)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Discovery was still {running} after {limit}.");
            if (app.Discovery.Progress is { } progress && progress.Text != shown)
                Log($"{progress.Fraction * 100:F0} % {progress.Phase}: {shown = progress.Text}");

            await app.RefreshAsync(Token);
            await Task.Delay(TimeSpan.FromSeconds(1), Token);
        }

        return app.Discovery;
    }

    private void Log(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss} {line}";
        report.Add(stamped);
        TestContext.Current.TestOutputHelper?.WriteLine(stamped);
    }
}
