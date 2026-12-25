using System.Diagnostics;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// A fresh install of the MSI in Windows Sandbox, whose service drives the simulated machine, with the app open on its
/// main page. The app and the sandbox stay up afterwards, to look at after a failure; the next run starts over.
/// </summary>
/// <remarks>
/// Not a class fixture: xUnit creates those even when it skips every explicit test, which would install the MSI on
/// every solution-wide run.
/// </remarks>
internal static class InstalledApp
{
    private static readonly Lazy<Task> Installed = new(InstallAsync);

    /// <summary>Installs and opens the app on the first call, and waits for that on every later one.</summary>
    public static Task ReadyAsync() => Installed.Value;

    /// <summary>Uninstalls what an earlier run installed, and removes what it saved, so the app starts as on a new PC.</summary>
    private const string Reset = """
        Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue | Stop-Process -Force
        Get-ChildItem HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall |
            Get-ItemProperty |
            Where-Object DisplayName -eq 'TinyFanControl' |
            ForEach-Object {
                $msiexec = Start-Process msiexec -ArgumentList '/x', $_.PSChildName, '/qn' -Wait -PassThru
                if ($msiexec.ExitCode -ne 0) { throw "Uninstalling the earlier run's install failed with $($msiexec.ExitCode)." }
            }
        'C:\Program Files\TinyFanControl', (Join-Path $env:LOCALAPPDATA 'TinyFanControl') |
            Where-Object { Test-Path $_ } |
            Remove-Item -Recurse -Force
        """;

    /// <summary>Points the installed service at the simulated machine, since the sandbox has no fans of its own, and has it log everything.</summary>
    private const string Simulate = $"""
        {SetEnvironment}'TinyFanControl__Backends__sim__Enabled=true', 'Logging__EventLog__LogLevel__TinyFanControl=Debug'
        Restart-Service {Sandbox.ServiceName} -Force
        """;

    /// <summary>Takes the settings the service reads on its next start.</summary>
    private const string SetEnvironment = $@"Set-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Services\{Sandbox.ServiceName} -Name Environment -Type MultiString -Value ";

    /// <summary>Makes the service crash, by a setting it can't read, until Windows has kept a dump of it. Then repairs it.</summary>
    private const string Crash = $$"""
        {{SetEnvironment}}'TinyFanControl__Backends__sim__Enabled=perhaps'
        try { Restart-Service {{Sandbox.ServiceName}} } catch { }
        for ($i = 0; $i -lt 60 -and -not (Test-Path '{{Sandbox.InstallFolder}}\Data\Dumps\TinyFanControl.Service.exe.*.dmp'); $i++) { Start-Sleep 1 }
        {{Simulate}}
        """;

    public static Task CrashServiceAsync() => Sandbox.PowerShellAsync(Crash);

    private static async Task InstallAsync()
    {
        await ReinstallAsync(await Sandbox.PushAsync(await LocateMsiAsync(), "tinyfancontrol-e2e.msi"));
        await Sandbox.PowerShellAsync(Simulate);
        await OpenFirstTimeAsync();
    }

    /// <summary>The MSI that <c>TINYFANCONTROL_E2E_MSI</c> names, or one built from this checkout.</summary>
    private static async Task<string> LocateMsiAsync() =>
        Environment.GetEnvironmentVariable("TINYFANCONTROL_E2E_MSI") is { Length: > 0 } given
            ? File.Exists(given) ? Path.GetFullPath(given) : throw new FileNotFoundException("TINYFANCONTROL_E2E_MSI names no file.", given)
            // Any version does: a run uninstalls the one before it.
            : await BuildMsiAsync("0.0.1");

    /// <summary>Takes away whatever an earlier run installed, and installs the MSI that was pushed to <paramref name="msi"/>.</summary>
    public static async Task ReinstallAsync(string msi)
    {
        await Sandbox.PowerShellAsync(Reset);
        await Sandbox.ExecAsync("msiexec", "/i", msi, "/qn", "/l*v", $"{msi}.log");
    }

    /// <summary>Opens the app for the first time, which is on the setup wizard, and skips it.</summary>
    public static async Task OpenFirstTimeAsync()
    {
        await Sandbox.LaunchAppAsync();
        await Sandbox.WaitForAsync("SkipButton", timeoutMs: 60_000);
        await Sandbox.UiAsync("invoke", "SkipButton");
        await Sandbox.WaitForAsync("UnassignedToggle");
    }

    /// <summary>Where the app keeps the machine setup, in the sandbox's PowerShell.</summary>
    private const string MachineFile = @"$env:LOCALAPPDATA\TinyFanControl\machine.json";

    /// <summary>Opens the app again, with <paramref name="machine"/> as the setup it saved before.</summary>
    public static async Task ReopenAsync(string machine)
    {
        await Sandbox.PowerShellAsync($"""
            Get-Process TinyFanControl.WinUI3 -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process
            Set-Content {MachineFile} '{machine}'
            """);
        await Sandbox.LaunchAppAsync();
        await Sandbox.WaitForAsync("Connected", timeoutMs: 60_000);
    }

    /// <summary>The machine setup as the app saved it.</summary>
    public static Task<string> SavedMachineAsync() => Sandbox.PowerShellAsync($"Get-Content {MachineFile}");

    /// <summary>Builds the MSI of <paramref name="version"/> from this checkout, and returns where it is.</summary>
    /// <remarks>Building another version deletes it, so copy it to keep it.</remarks>
    public static async Task<string> BuildMsiAsync(string version)
    {
        var installer = Path.Combine(RepositoryRoot(), "src", "TinyFanControl.Installer");
        var build = new ProcessStartInfo("dotnet") { UseShellExecute = false };
        // No build servers: MSBuild's reused nodes would outlive the tests and hold the runner's output open.
        foreach (var arg in new[] { "build", installer, $"-p:Version={version}", "--disable-build-servers", "-nologo", "-v", "q" })
        {
            build.ArgumentList.Add(arg);
        }

        using var process = Process.Start(build) ?? throw new InvalidOperationException("dotnet didn't start.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Building the MSI failed with {process.ExitCode}.");
        }

        return Path.Combine(installer, "bin", "Release", $"TinyFanControl-{version}-x64.msi");
    }

    internal static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "TinyFanControl.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("The tests run outside the repository; set TINYFANCONTROL_E2E_MSI instead.");
    }
}
