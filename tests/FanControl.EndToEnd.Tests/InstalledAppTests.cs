using Xunit;

namespace FanControl.EndToEnd.Tests;

/// <summary>
/// The service, the app and the command line as the MSI installs them, talking to each other. Explicit: each run
/// installs the MSI in Windows Sandbox, which takes minutes, so solution-wide runs skip them. Keep them in this one
/// class: xUnit runs a class's tests one at a time, and they share one sandbox and one app.
/// </summary>
/// <remarks>
/// Needs Windows Sandbox and the winapp CLI (<c>winget install Microsoft.WinAppCli</c>). Builds the MSI first, unless
/// <c>FANCONTROL_E2E_MSI</c> names one:
/// <code>dotnet test --project tests/FanControl.EndToEnd.Tests -- --explicit only</code>
/// </remarks>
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
        await Sandbox.ExecAsync(Sandbox.Cli, "profile", "--id", profileId);

        await Sandbox.WaitForAsync("ProfilePicker", profileName);
    }
}
