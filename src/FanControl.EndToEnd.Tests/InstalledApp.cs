using System.Diagnostics;
using System.Text;
using Xunit;

namespace FanControl.EndToEnd.Tests;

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
        Get-Process FanControl.WinUI3 -ErrorAction SilentlyContinue | Stop-Process -Force
        Get-ChildItem HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall |
            Get-ItemProperty |
            Where-Object DisplayName -eq 'Fan Control' |
            ForEach-Object {
                $msiexec = Start-Process msiexec -ArgumentList '/x', $_.PSChildName, '/qn' -Wait -PassThru
                if ($msiexec.ExitCode -ne 0) { throw "Uninstalling the earlier run's install failed with $($msiexec.ExitCode)." }
            }
        'C:\Program Files\FanControl', (Join-Path $env:LOCALAPPDATA 'FanControl') |
            Where-Object { Test-Path $_ } |
            Remove-Item -Recurse -Force
        """;

    /// <summary>Points the installed service at the simulated machine; the sandbox has no fans of its own.</summary>
    private const string Simulate = $"""
        Set-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Services\{Sandbox.ServiceName} -Name Environment -Type MultiString -Value 'FanControl__Backends__sim__Enabled=true'
        Restart-Service {Sandbox.ServiceName}
        """;

    private static async Task InstallAsync()
    {
        var msi = await Sandbox.PushAsync(await LocateMsiAsync(), "fancontrol-e2e.msi");

        await RunPowerShellAsync(Reset);
        await Sandbox.ExecAsync("msiexec", "/i", msi, "/qn", "/l*v", $"{msi}.log");
        await RunPowerShellAsync(Simulate);

        // A new install opens on the setup wizard.
        await Sandbox.LaunchAppAsync();
        await Sandbox.WaitForAsync("SkipButton", timeoutMs: 60_000);
        await Sandbox.UiAsync("invoke", "SkipButton");
        await Sandbox.WaitForAsync("UnassignedToggle");
    }

    /// <summary>
    /// Runs a script, sent encoded so that no quote in it is lost on the way into the sandbox. PowerShell fails it when
    /// its last command fails, even one told to continue silently, so the scripts check before they act instead.
    /// </summary>
    private static Task<string> RunPowerShellAsync(string script) => Sandbox.ExecAsync(
        // Text: errors as messages, not serialized objects.
        "powershell", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand",
        Convert.ToBase64String(Encoding.Unicode.GetBytes(
            $"$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n{script}")));

    /// <summary>The MSI that <c>FANCONTROL_E2E_MSI</c> names, or one built from this checkout.</summary>
    private static async Task<string> LocateMsiAsync()
    {
        if (Environment.GetEnvironmentVariable("FANCONTROL_E2E_MSI") is { Length: > 0 } given)
        {
            return File.Exists(given) ? Path.GetFullPath(given) : throw new FileNotFoundException("FANCONTROL_E2E_MSI names no file.", given);
        }

        // Any version does: a run uninstalls the one before it.
        const string version = "0.0.1";
        var installer = Path.Combine(RepositoryRoot(), "src", "FanControl.Installer");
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

        return Path.Combine(installer, "bin", "Release", $"FanControl-{version}-x64.msi");
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "FanControl.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("The tests run outside the repository; set FANCONTROL_E2E_MSI instead.");
    }
}
