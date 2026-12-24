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
        for (var i = 0; i < 5; i++)
        {
            var look = Stopwatch.StartNew();
            var (_, output) = await Programs.TryRunAsync("winapp", "ui", "wait-for", "SkipButton", "--timeout", "1000", "-a", "NoSuchApp", "--on", "local");
            await File.AppendAllTextAsync(log, $"winapp looked for an app that isn't there: {look.ElapsedMilliseconds} ms, {output.Trim().ReplaceLineEndings(" ")}{Environment.NewLine}");
        }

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
                var gap = await Sandbox.PowerShellAsync($$"""
                    Start-Process explorer.exe '"{{Sandbox.App}}"' -Wait
                    $clock = [Diagnostics.Stopwatch]::StartNew()
                    while (-not (Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 5; if ($clock.Elapsed.TotalSeconds -gt 30) { 'never'; exit 0 } }
                    [int]$clock.Elapsed.TotalMilliseconds
                    """);
                steps += $" launched {clock.Elapsed.TotalSeconds:F1} (its process came {gap.Trim()} ms after explorer.exe ended)";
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
