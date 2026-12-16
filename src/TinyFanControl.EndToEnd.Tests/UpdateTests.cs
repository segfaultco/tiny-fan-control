using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// A release as installed copies get it, rehearsed before the first real one: the app updates version N to N+1 when the
/// user asks, and Windows Installer takes back N+2, whose service can't start. Explicit, like the rest, and slower: it
/// builds three MSIs, and waits twice for the check for updates that the service makes 5 minutes after it starts.
/// </summary>
[Collection(nameof(Sandbox))]
[SupportedOSPlatform("windows")]
public sealed partial class UpdateTests
{
    private const string First = "1.0.0";
    private const string Next = "1.1.0";
    private const string Broken = "1.2.0";

    /// <summary>
    /// Waits for the app to close for an install and to open again, and says what showed up meanwhile and what runs then.
    /// Explorer is the user's own: the app should run as it does.
    /// </summary>
    private const string FollowInstall = $$"""
        Add-Type -TypeDefinition @'
        using System;
        using System.Runtime.InteropServices;
        public static class Elevation
        {
            [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
            [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int type, out int value, int length, out int returned);
            [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

            // TokenElevationType: 1 without a split token (UAC off, or no administrator), 2 elevated, 3 limited.
            public static int TypeOf(IntPtr process)
            {
                IntPtr token;
                int value, returned;
                if (!OpenProcessToken(process, 8, out token)) return -1;
                GetTokenInformation(token, 18, out value, 4, out returned);
                CloseHandle(token);
                return value;
            }
        }
        '@

        $deadline = (Get-Date).AddMinutes(10)
        while (Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue) {
            if ((Get-Date) -gt $deadline) { throw "The app didn't close for the install." }
            Start-Sleep -Milliseconds 200
        }
        $prompts = @()
        do {
            Start-Sleep -Milliseconds 500
            $prompts += @(Get-Process consent, msiexec -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -eq 'consent' -or $_.MainWindowHandle -ne 0 } |
                ForEach-Object { "$($_.Name) $($_.MainWindowTitle)" })
        } until ((Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue) -or (Get-Date) -gt $deadline)
        Start-Sleep 10 # for a second one to show up, if there were one

        "prompts=$(($prompts | Select-Object -Unique) -join '; ')"
        $apps = @(Get-Process TinyFanControl.WinUI3 -IncludeUserName -ErrorAction SilentlyContinue)
        "apps=$($apps.Count)"
        $apps | ForEach-Object { "app=$($_.UserName)"; "app elevation=$([Elevation]::TypeOf($_.Handle))" }
        Get-Process explorer -IncludeUserName | Sort-Object StartTime | Select-Object -First 1 | ForEach-Object {
            "explorer=$($_.UserName)"
            "explorer elevation=$([Elevation]::TypeOf($_.Handle))"
        }
        "version=$((Get-ChildItem HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall | Get-ItemProperty | Where-Object DisplayName -eq 'TinyFanControl').DisplayVersion)"
        "service=$((Get-Service {{Sandbox.ServiceName}}).Status)"
        Get-ScheduledTask -TaskName 'TinyFanControl *' -ErrorAction SilentlyContinue |
            Where-Object TaskName -ne 'TinyFanControl E2E feed' |
            ForEach-Object { "task=$($_.TaskName) until $($_.Triggers[0].EndBoundary)" }
        Select-String '{{Sandbox.InstallFolder}}\Data\update.log' -Pattern 'Error 1920|success or error status' | ForEach-Object { "log=$($_.Line)" }
        """;

    /// <summary>Waits until Task Scheduler has removed the task that opened the app, which it should after 5 minutes.</summary>
    private const string WaitForTaskToGo = """
        $deadline = (Get-Date).AddMinutes(10)
        while (Get-ScheduledTask -TaskName 'TinyFanControl *' -ErrorAction SilentlyContinue | Where-Object TaskName -ne 'TinyFanControl E2E feed') {
            if ((Get-Date) -gt $deadline) { throw 'The task that opened the app is still there.' }
            Start-Sleep 5
        }
        "gone=$(Get-Date -Format o)"
        "apps=$(@(Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue).Count)"
        """;

    /// <summary>A second copy that the launch started hands over to the first and ends.</summary>
    private const string CountApps = """
        Start-Sleep 5
        "apps=$(@(Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue).Count)"
        """;

    // The watchdog relies on Windows to restart a hung service. A rollback can restore the service but lose that policy.
    private const string CrashAndWaitForRecovery = $$"""
        $service = Get-CimInstance Win32_Service -Filter "Name='{{Sandbox.ServiceName}}'"
        if ($service.State -ne 'Running') { throw 'The restored service is not running.' }
        Stop-Process -Id $service.ProcessId -Force
        $deadline = (Get-Date).AddSeconds(45)
        do {
            Start-Sleep 1
            $current = Get-CimInstance Win32_Service -Filter "Name='{{Sandbox.ServiceName}}'"
            if ((Get-Date) -gt $deadline) { throw 'Windows did not restart the restored service.' }
        } until ($current.State -eq 'Running' -and $current.ProcessId -ne $service.ProcessId)
        """;

    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("tinyfancontrol-e2e-update-");

    [Fact(Explicit = true)]
    public async Task AppUpdatesTheServiceAndWindowsTakesBackAReleaseThatCantStart()
    {
        using var feed = new UpdateFeed();
        try
        {
            // Each build deletes the one before, so the later two are kept aside.
            var first = await Sandbox.PushAsync(await InstalledApp.BuildMsiAsync(First), $"TinyFanControl-{First}-x64.msi");
            var next = Keep(await InstalledApp.BuildMsiAsync(Next));
            var broken = Keep(await InstalledApp.BuildMsiAsync(Broken));
            BreakService(broken);

            await InstalledApp.ReinstallAsync(first);
            var recovery = await Sandbox.ExecAsync("sc.exe", "qfailure", Sandbox.ServiceName);
            await feed.StartAsync();
            await UpdateFromAsync(feed);
            await feed.PublishAsync(Next, next);

            var curve = CurveId().Match(await Sandbox.ExecAsync(
                Sandbox.Cli, "attach-curve", "--fan-id", "sim:case", "--sensor-id", "sim:cpu", "--points", "30:20,60:50,80:100")).Value;
            await InstalledApp.OpenFirstTimeAsync();

            // N to N+1. That msiexec ends well shows that it went on after it stopped the service that started it.
            await InstallFromTheAppAsync(Next);
            var updated = await ReportAsync(FollowInstall);
            AssertAppIsBack(updated);
            Assert.Equal([Next], updated["version"]);
            Assert.Equal(["Running"], updated["service"]);
            Assert.Equal(recovery, await Sandbox.ExecAsync("sc.exe", "qfailure", Sandbox.ServiceName));
            Assert.Contains(updated["log"], line => line.EndsWith("Installation success or error status: 0.", StringComparison.Ordinal));
            Assert.Contains(curve, await Sandbox.ExecAsync(Sandbox.Cli, "list"));

            await Sandbox.LaunchAppAsync();
            await Sandbox.WaitForAsync($"Updated to version {Next}");
            Assert.Equal(["1"], (await ReportAsync(CountApps))["apps"]); // the window opened in the app that was there

            // N+1 to N+2, which Windows Installer has to take back. Meanwhile, the task that opened the app goes, and the app stays.
            await feed.PublishAsync(Broken, broken);
            Assert.Equal(["1"], (await ReportAsync(WaitForTaskToGo))["apps"]);

            await InstallFromTheAppAsync(Broken);
            var failed = await ReportAsync(FollowInstall);
            AssertAppIsBack(failed);
            Assert.Contains(failed["log"], line => line.Contains("Error 1920.", StringComparison.Ordinal)); // the service didn't start
            Assert.Equal([Next], failed["version"]);
            Assert.Equal(["Running"], failed["service"]);
            Assert.Contains(curve, await Sandbox.ExecAsync(Sandbox.Cli, "list"));

            await Sandbox.LaunchAppAsync();
            await Sandbox.WaitForAsync("The update isn't installed");
            await Sandbox.WaitForAsync($"Version {Broken} wasn't installed. TinyFanControl is still on version {Next}.");

            var restored = await Sandbox.ExecAsync("sc.exe", "qfailure", Sandbox.ServiceName);
            await Sandbox.PowerShellAsync(CrashAndWaitForRecovery);
            Assert.Equal(recovery, restored);
            Assert.Contains(curve, await Sandbox.ExecAsync(Sandbox.Cli, "list"));
        }
        finally
        {
            await UpdateFeed.StopAsync();
            await Sandbox.PowerShellAsync($"Remove-Item '{Sandbox.WorkFolder}\\TinyFanControl-*.msi*'");
            temporary.Delete(recursive: true);
        }
    }

    /// <summary>Once, without anything asking the user first, as the user it was open for, and no more elevated than Explorer.</summary>
    private static void AssertAppIsBack(ILookup<string, string> report)
    {
        Assert.Equal([""], report["prompts"]);
        Assert.Equal(["1"], report["apps"]);
        Assert.EndsWith(@"\WDAGUtilityAccount", Assert.Single(report["app"]));
        Assert.Equal(report["explorer"], report["app"]);
        Assert.Equal(report["explorer elevation"], report["app elevation"]);
        Assert.NotEqual(["2"], report["app elevation"]);
    }

    /// <summary>Runs a script that reports in lines of <c>name=value</c>, and logs it.</summary>
    private static async Task<ILookup<string, string>> ReportAsync(string script)
    {
        var report = await Sandbox.PowerShellAsync(script);
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        return report
            .Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.Contains('='))
            .ToLookup(line => line[..line.IndexOf('=')], line => line[(line.IndexOf('=') + 1)..]);
    }

    /// <summary>Has the service take its updates from <paramref name="feed"/>, and drive the simulated machine.</summary>
    /// <remarks>
    /// The test supplies appsettings.json outside the MSI so the same settings apply across upgrades and rollback.
    /// </remarks>
    private async Task UpdateFromAsync(UpdateFeed feed)
    {
        var settings = Path.Combine(temporary.FullName, "appsettings.json");
        await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new
        {
            TinyFanControl = new { Backends = new { sim = new { Enabled = true } }, Updates = feed.Settings },
        }));
        var pushed = await Sandbox.PushAsync(settings, "appsettings.json");
        await Sandbox.PowerShellAsync($"""
            Move-Item '{pushed}' '{Sandbox.InstallFolder}\Service\appsettings.json' -Force
            Restart-Service {Sandbox.ServiceName} -Force
            """);
    }

    /// <summary>Waits for the app to offer the update, which it does after the service's first check, and installs it.</summary>
    private static async Task InstallFromTheAppAsync(string version)
    {
        await Sandbox.WaitForAsync($"Version {version} is available", timeoutMs: 7 * 60_000);
        await Sandbox.UiAsync("invoke", "Install", "--type", "Button");
        await Sandbox.WaitForAsync("PrimaryButton");
        await Sandbox.UiAsync("wait-for", "Install the latest update?", "--type", "Window");
        await Sandbox.UiAsync("invoke", "PrimaryButton");
    }

    private string Keep(string msi)
    {
        var kept = Path.Combine(temporary.FullName, Path.GetFileName(msi));
        File.Copy(msi, kept);
        return kept;
    }

    /// <summary>Has the MSI's service fail as it starts, on a setting that it can't read, as on a release that can't load.</summary>
    private static void BreakService(string msi)
    {
        dynamic installer = Activator.CreateInstance(Type.GetTypeFromProgID("WindowsInstaller.Installer", throwOnError: true)!)!;
        var database = installer.OpenDatabase(msi, 1); // in a transaction
        var view = database.OpenView("UPDATE `ServiceInstall` SET `Arguments` = '--TinyFanControl:Backends:sim:Enabled=perhaps'");
        view.Execute();
        view.Close();
        database.Commit();

        // Until then, the file stays open.
        Marshal.FinalReleaseComObject(view);
        Marshal.FinalReleaseComObject(database);
        Marshal.FinalReleaseComObject(installer);
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex CurveId();
}
