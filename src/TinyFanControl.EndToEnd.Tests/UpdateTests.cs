using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// A release, rehearsed before it is published: it installs over the last one, its app updates it to the next version when
/// the user asks, and Windows Installer takes back one whose service can't start. Explicit, like the rest, and slower: it
/// builds the MSIs of the later versions, and waits twice for the check for updates that the service makes 5 minutes after
/// it starts.
/// </summary>
[Collection(nameof(Sandbox))]
public sealed partial class UpdateTests : IDisposable
{
    // Newer than any release, and than what InstalledApp builds.
    private const string Next = "255.1.0";
    private const string Broken = "255.2.0";

    /// <summary>What Windows lists as installed: one version, unless an update left the one before.</summary>
    private const string Versions = """
        Get-ChildItem HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall | Get-ItemProperty |
            Where-Object DisplayName -eq 'TinyFanControl' | ForEach-Object { "version=$($_.DisplayVersion)" }
        """;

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
        {{Versions}}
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

    public void Dispose() => temporary.Delete(recursive: true);

    /// <summary>What people have installed is the last release, not a build of this checkout.</summary>
    [Fact(Explicit = true)]
    public async Task LastReleaseUpdatesAndKeepsItsCurve()
    {
        await InstalledApp.ReinstallAsync(await Sandbox.PushAsync(await DownloadLastReleaseAsync(), "last-release.msi"));
        await ConfigureServiceAsync();
        var curve = await AttachCurveAsync();
        var released = Assert.Single((await ReportAsync(Versions))["version"]);

        await InstalledApp.InstallAsync(await InstalledApp.MsiAsync());

        Assert.NotEqual(released, Assert.Single((await ReportAsync(Versions))["version"]));
        Assert.Contains(curve, await Sandbox.ExecAsync(Sandbox.Cli, "list"));
        await InstalledApp.OpenFirstTimeAsync();
        await Sandbox.WaitForAsync("UnassignedToggle", "Unassigned fans · 4"); // the fifth has the curve
    }

    [Fact(Explicit = true)]
    public async Task AppUpdatesTheServiceAndWindowsTakesBackAReleaseThatCantStart()
    {
        using var feed = new UpdateFeed();
        try
        {
            // Each build deletes the one before, so they are kept aside.
            var first = await InstalledApp.MsiAsync();
            var next = Keep(await InstalledApp.BuildMsiAsync(Next));
            var broken = Keep(await InstalledApp.BuildMsiAsync(Broken));
            BreakService(broken);

            await InstalledApp.ReinstallAsync(first);
            var recovery = await Sandbox.ExecAsync("sc.exe", "qfailure", Sandbox.ServiceName);
            await feed.StartAsync();
            await ConfigureServiceAsync(feed);
            await feed.PublishAsync(Next, next);

            var curve = await AttachCurveAsync();
            await InstalledApp.OpenFirstTimeAsync();

            // To the next version. That msiexec ends well shows that it went on after it stopped the service that started it.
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

            // To the broken one, which Windows Installer has to take back. Meanwhile, the task that opened the app goes, and the app stays.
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
        }
    }

    /// <summary>Once, without anything asking the user first, as the user it was open for, and no more elevated than Explorer.</summary>
    private static void AssertAppIsBack(ILookup<string, string> report)
    {
        Assert.Equal([""], report["prompts"]);
        Assert.Equal(["1"], report["apps"]);
        Assert.Equal(Assert.Single(report["explorer"]), Assert.Single(report["app"]));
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

    /// <summary>Gets the MSI that anyone who installs TinyFanControl today gets.</summary>
    private async Task<string> DownloadLastReleaseAsync()
    {
        using var release = new HttpClient { BaseAddress = new Uri("https://github.com/segfaultco/tiny-fan-control/releases/latest/download/") };
        var name = MsiName().Match(await release.GetStringAsync("SHA256SUMS")).Value;
        var path = Path.Combine(temporary.FullName, name);
        await File.WriteAllBytesAsync(path, await release.GetByteArrayAsync(name));
        return path;
    }

    /// <summary>Has the service drive the simulated machine, and take its updates from <paramref name="feed"/>.</summary>
    /// <remarks>
    /// The test supplies appsettings.json outside the MSI so the same settings apply across upgrades and rollback.
    /// </remarks>
    private async Task ConfigureServiceAsync(UpdateFeed? feed = null)
    {
        var settings = Path.Combine(temporary.FullName, "appsettings.json");
        await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new
        {
            TinyFanControl = new { Backends = new { sim = new { Enabled = true } }, Updates = feed?.Settings },
        }));
        var pushed = await Sandbox.PushAsync(settings, "appsettings.json");
        await Sandbox.PowerShellAsync($"""
            Move-Item '{pushed}' '{Sandbox.InstallFolder}\Service\appsettings.json' -Force
            Restart-Service {Sandbox.ServiceName} -Force
            """);
    }

    /// <summary>Gives a fan a curve, and gets the curve's id.</summary>
    private static async Task<string> AttachCurveAsync()
    {
        var output = await Sandbox.ExecAsync(
            Sandbox.Cli, "attach-curve", "--fan-id", "sim:case", "--sensor-id", "sim:cpu", "--points", "30:20,60:50,80:100");
        var id = CurveId().Match(output);
        Assert.True(id.Success, $"No curve id in: {output}"); // without one, every later look for it would find it
        return id.Value;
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

    [GeneratedRegex(@"TinyFanControl-\S+-x64\.msi")]
    private static partial Regex MsiName();
}
