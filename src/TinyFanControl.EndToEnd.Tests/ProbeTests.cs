#pragma warning disable xUnit1051
using System.Diagnostics;
using System.Globalization;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>Scratch: how often the app doesn't come up right after an install, and why.</summary>
[Collection(nameof(Sandbox))]
public sealed class ProbeTests
{
    [Fact(Explicit = true)]
    public async Task Cycles()
    {
        var log = Path.Combine(InstalledApp.RepositoryRoot(), "cycles.log");
        var msi = await InstalledApp.MsiAsync();
        var cycles = int.Parse(Environment.GetEnvironmentVariable("CYCLES") ?? "3", CultureInfo.InvariantCulture);
        var failures = 0;
        for (var cycle = 1; cycle <= cycles; cycle++)
        {
            var clock = Stopwatch.StartNew();
            var steps = $"{DateTime.Now:HH:mm:ss.fff} cycle {cycle}:";
            try
            {
                await InstalledApp.ReinstallAsync(msi);
                steps += $" installed {clock.Elapsed.TotalSeconds:F1}";
                await Sandbox.PowerShellAsync(InstalledApp.Simulate);
                steps += $" restarted {clock.Elapsed.TotalSeconds:F1}";
                await Sandbox.LaunchAppAsync();
                steps += $" launched {clock.Elapsed.TotalSeconds:F1}";
                await Sandbox.WaitForAsync("SkipButton", timeoutMs: 20_000);
                steps += $" shown {clock.Elapsed.TotalSeconds:F1}";
                await Sandbox.UiAsync("invoke", "SkipButton");
                await Sandbox.WaitForAsync("UnassignedToggle");
                await File.AppendAllTextAsync(log, $"{steps} done {clock.Elapsed.TotalSeconds:F1}{Environment.NewLine}");
            }
            catch (Exception exception)
            {
                failures++;
                await File.AppendAllTextAsync(log, $"{steps} FAILED {clock.Elapsed.TotalSeconds:F1}: {exception.Message}{Environment.NewLine}");
                var why = await Programs.TryRunAsync("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(InstalledApp.RepositoryRoot(), ".github", "probe.ps1"), "why", $"cycle-{cycle}");
                await File.AppendAllTextAsync(log, why.Output);
            }
        }

        Assert.Equal(0, failures);
    }
}
