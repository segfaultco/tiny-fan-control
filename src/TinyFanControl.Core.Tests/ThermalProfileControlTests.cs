using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Core.Tests;

public sealed class ThermalProfileControlTests
{
    private static readonly ThermalProfile Quiet = new("sim:profile/quiet", "Quiet");
    private static readonly ThermalProfile Balanced = new("sim:profile/balanced", "Balanced");

    [Fact]
    public void Constructor_ThrowsWithoutProfiles()
    {
        Assert.Throws<ArgumentException>(() => new ThermalProfileControl("profiles-1", []));
    }

    [Fact]
    public void Constructor_ThrowsWhenTwoProfilesShareAnId()
    {
        Assert.Throws<ArgumentException>(() => new ThermalProfileControl("profiles-1",
        [
            Quiet,
            new ThermalProfile("SIM:PROFILE/QUIET", "Quieter")
        ]));
    }

    [Fact]
    public async Task SelectAsync_SwitchesTheFirmwareAndMarksTheProfileActive()
    {
        string? selectedId = null;
        var control = new ThermalProfileControl("profiles-1", [Quiet, Balanced])
        {
            SelectHandler = (profileId, _) =>
            {
                selectedId = profileId;
                return Task.CompletedTask;
            }
        };

        await control.SelectAsync("sim:profile/quiet", TestContext.Current.CancellationToken);

        Assert.Equal("sim:profile/quiet", selectedId);
        Assert.Equal("sim:profile/quiet", control.ActiveProfileId);
    }

    [Fact]
    public async Task SelectAsync_ThrowsForAnUnknownProfile()
    {
        var handlerCalls = 0;
        var control = new ThermalProfileControl("profiles-1", [Quiet, Balanced])
        {
            SelectHandler = (_, _) =>
            {
                handlerCalls++;
                return Task.CompletedTask;
            }
        };

        await Assert.ThrowsAsync<ArgumentException>(() => control.SelectAsync("sim:profile/performance", TestContext.Current.CancellationToken));

        Assert.Equal(0, handlerCalls);
    }

    [Fact]
    public async Task SelectAsync_MatchesTheIdIgnoringCase()
    {
        string? selectedId = null;
        var control = new ThermalProfileControl("profiles-1", [Quiet, Balanced])
        {
            SelectHandler = (profileId, _) =>
            {
                selectedId = profileId;
                return Task.CompletedTask;
            }
        };

        await control.SelectAsync("SIM:PROFILE/QUIET", TestContext.Current.CancellationToken);

        Assert.Equal("sim:profile/quiet", selectedId);
    }

    [Fact]
    public async Task Refresh_ReadsTheActiveProfile()
    {
        var control = new ThermalProfileControl("profiles-1", [Quiet, Balanced])
        {
            RefreshHandler = _ => ValueTask.FromResult<string?>("sim:profile/balanced")
        };

        await control.Refresh(TestContext.Current.CancellationToken);

        Assert.Equal("sim:profile/balanced", control.ActiveProfileId);
    }

    [Fact]
    public async Task Refresh_DoesNothingWithoutAHandler()
    {
        var control = new ThermalProfileControl("profiles-1", [Quiet, Balanced]);

        await control.Refresh(TestContext.Current.CancellationToken);

        Assert.Null(control.ActiveProfileId);
    }

    [Fact]
    public void Contains_FindsProfilesByIdIgnoringCase()
    {
        var control = new ThermalProfileControl("profiles-1", [Quiet, Balanced]);

        Assert.True(control.Contains("SIM:PROFILE/BALANCED"));
    }
}
