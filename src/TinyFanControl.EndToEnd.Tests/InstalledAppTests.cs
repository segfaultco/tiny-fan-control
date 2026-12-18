using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// The service, the app and the command line as the MSI installs them, talking to each other. Explicit: each run
/// installs the MSI in Windows Sandbox, which takes minutes, so solution-wide runs skip them. Keep them in this one
/// class: xUnit runs a class's tests one at a time, and they share one sandbox and one app.
/// </summary>
/// <remarks>
/// Needs Windows Sandbox and the winapp CLI (<c>winget install Microsoft.WinAppCli</c>). Builds the MSI first, unless
/// <c>TINYFANCONTROL_E2E_MSI</c> names one:
/// <code>dotnet test --project src/TinyFanControl.EndToEnd.Tests -- --explicit only</code>
/// </remarks>
[Collection(nameof(Sandbox))] // with UpdateTests, which install other versions: never at the same time
public sealed class InstalledAppTests : IAsyncLifetime
{
    /// <summary>Runs before each test that runs, and only then.</summary>
    public async ValueTask InitializeAsync() => await InstalledApp.ReadyAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact(Explicit = true)]
    public async Task CommandLineListsTheSimulatedMachine()
    {
        var list = await Sandbox.ExecAsync(Sandbox.Cli, "list");

        Assert.Contains("sim:cpu-fan", list);
        Assert.Contains("sim:profile/quiet", list);
    }

    [Fact(Explicit = true)]
    public async Task AppShowsTheServicesFans()
    {
        await Sandbox.WaitForAsync("Connected");
        await Sandbox.WaitForAsync("UnassignedToggle", "Unassigned fans · 5");
    }

    [Theory(Explicit = true)]
    [InlineData("sim:profile/quiet", "Quiet")]
    [InlineData("sim:profile/performance", "Performance")]
    public async Task AppFollowsAProfileChosenOnTheCommandLine(string profileId, string profileName)
    {
        await Sandbox.ExecAsync(Sandbox.Cli, "thermal-profile", "--id", profileId);

        await Sandbox.WaitForAsync("ProfilePicker", profileName);
    }

    /// <summary>The whole way from a crash to what a tester sends: Windows keeps the dump, and the command line finds it all.</summary>
    [Fact(Explicit = true)]
    public async Task DiagnosticsHaveTheCrashOfTheService()
    {
        await InstalledApp.CrashServiceAsync();
        await Sandbox.WaitForAsync("Connected");

        const string zip = $@"{Sandbox.WorkFolder}\diagnostics.zip";
        await Sandbox.ExecAsync(Sandbox.Cli, "diagnostics", "--output", zip, "--dumps");
        var diagnostics = await Sandbox.PowerShellAsync($"""
            Expand-Archive '{zip}' '{Sandbox.WorkFolder}\diagnostics' -Force
            Set-Location '{Sandbox.WorkFolder}\diagnostics'
            Get-ChildItem -Recurse -File | ForEach-Object Name
            Get-Content service.txt, machine.txt, events-application.txt, events-system.txt
            """);

        Assert.Contains("== sim: Supported.", diagnostics); // the service's own report
        Assert.Contains("TinyFanControl.Service.exe.", diagnostics); // the dump
        Assert.Contains("Failed to convert configuration value", diagnostics); // the exception
        Assert.Contains("TinyFanControl.Service.HardwareBackends.AddHardwareBackends", diagnostics); // where: Native AOT keeps method names, not line numbers
        Assert.Contains("Service Control Manager 7000", diagnostics); // and that the service failed to start
        Assert.Contains("TinyFanControl service starting", diagnostics); // the log of everything, switched on
    }
}
