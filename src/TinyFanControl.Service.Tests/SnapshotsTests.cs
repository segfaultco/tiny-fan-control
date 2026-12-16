using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.App.Persistence;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using TinyFanControl.Ipc;
using Xunit;

namespace TinyFanControl.Service.Tests;

public sealed class SnapshotsTests : IAsyncLifetime
{
    private readonly string stateDirectory = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));
    private readonly TinyFanControlApp app;

    public SnapshotsTests()
    {
        app = new TinyFanControlApp(
            new HardwareRuntime([SimulatedBackend.CreateShowcase()]),
            new TinyFanControlAppPersister(Path.Combine(stateDirectory, "tinyfancontrol-state.json")));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await app.InitAsync(Token);

    public async ValueTask DisposeAsync()
    {
        app.Dispose();
        if (Directory.Exists(stateDirectory))
            Directory.Delete(stateDirectory, recursive: true);
    }

    [Fact]
    public void Of_DescribesWhatDrivesEachFan()
    {
        var fans = Snapshots.Of(app).Fans.ToDictionary(fan => fan.Id);

        var duty = fans["sim:case"].Control!;
        Assert.Equal((ControlKindDto.Duty, 100f), (duty.Kind, duty.MaxPercent));

        var levels = fans["sim:cpu-fan"].Control!;
        var levelController = (LevelController)ControllerOf("sim:cpu-fan");
        Assert.Equal(ControlKindDto.Levels, levels.Kind);
        Assert.Equal(levelController.Levels.Select(level => new FanLevelDto(level.Label, level.Percent)), levels.Levels);
        Assert.Equal(levelController.Levels[^1].Percent, levels.MaxPercent);

        var firmware = fans["sim:gpu-fan"].Control!;
        var shape = ((FirmwareCurveController)ControllerOf("sim:gpu-fan")).Shape;
        Assert.Equal(ControlKindDto.FirmwareCurve, firmware.Kind);
        Assert.Equal(shape.TemperaturesC, firmware.FirmwareTemperaturesC);
        Assert.Equal(shape.MinPercents, firmware.FirmwareMinPercents);
        Assert.Equal(shape.MaxPercent, (int)firmware.MaxPercent);

        var boost = fans["sim:exhaust"].Control!;
        Assert.Equal((ControlKindDto.Boost, 50f), (boost.Kind, boost.MaxPercent));

        Assert.Null(fans["sim:pump"].Control);
    }

    [Fact]
    public async Task Of_ReportsWhatEachFanWasLastSetTo()
    {
        foreach (var fanId in (string[])["sim:case", "sim:cpu-fan", "sim:gpu-fan", "sim:exhaust"])
        {
            await app.SaveFanCurveAsync(new FanCurveDefinition(null, fanId, "sim:cpu", [fanId], [(30f, 20), (70f, 90)], ProbeIntervalMs: 1), Token);
        }

        await app.ApplyCurvesAsync(Token);

        var fans = Snapshots.Of(app).Fans.ToDictionary(fan => fan.Id);
        Assert.Equal(((DutyController)ControllerOf("sim:case")).Duty, fans["sim:case"].AppliedPercentage);
        Assert.Equal(((BoostController)ControllerOf("sim:exhaust")).Boost, fans["sim:exhaust"].AppliedPercentage);

        var levels = (LevelController)ControllerOf("sim:cpu-fan");
        Assert.Equal(levels.Level, fans["sim:cpu-fan"].AppliedLevel);
        Assert.Equal(levels.Levels[levels.Level!.Value].Percent, fans["sim:cpu-fan"].AppliedPercentage);

        var firmware = (FirmwareCurveController)ControllerOf("sim:gpu-fan");
        Assert.Equal(firmware.UploadedTable!.Percentages, fans["sim:gpu-fan"].UploadedTable);
        Assert.Null(fans["sim:gpu-fan"].AppliedPercentage);
    }

    [Fact]
    public async Task Of_ReportsWhatADegradedFanRuns()
    {
        await app.SaveFanCurveAsync(new FanCurveDefinition(null, "sim:case", "sim:cpu", ["sim:case"], [(30f, 20), (70f, 90)], ProbeIntervalMs: 1), Token);
        await app.ApplyCurvesAsync(Token);
        Assert.Null(Snapshots.Of(app).Fans.Single(fan => fan.Id == "sim:case").RunningPercentage);

        ((DutyController)ControllerOf("sim:case")).RunningDuty = 12f;

        Assert.Equal(12f, Snapshots.Of(app).Fans.Single(fan => fan.Id == "sim:case").RunningPercentage);
    }

    [Fact]
    public async Task Of_ReportsAFanLeftToItsFirmware()
    {
        await app.SetFanModeAsync("sim:case", FanMode.Auto, Token);

        var fan = Snapshots.Of(app).Fans.Single(candidate => candidate.Id == "sim:case");

        Assert.Equal(FanModeDto.Auto, fan.Mode);
        Assert.Null(fan.AppliedPercentage);
    }

    [Fact]
    public async Task Of_ListsTheBackendsAndTheThermalProfiles()
    {
        await app.RefreshAsync(Token);

        var snapshot = Snapshots.Of(app);

        var backend = Assert.Single(snapshot.Backends);
        Assert.Equal((SimulatedBackend.BackendId, ProbeResultDto.Supported), (backend.Id, backend.Probe));
        Assert.Equal(["Quiet", "Balanced", "Performance"], snapshot.Profiles.Select(profile => profile.Name));
        Assert.Equal("Balanced", Assert.Single(snapshot.Profiles, profile => profile.IsActive).Name);
    }

    [Fact]
    public void Of_HasNoDiscoveryWhereTheServiceCantLook()
    {
        Assert.Null(Snapshots.Of(app).Discovery);
    }

    [Fact]
    public void Of_TellsWhatDiscoveryFoundAndHowItsTestWent()
    {
        var fake = new FakeTinyFanControlApp
        {
            Discovery = new DiscoveryStatus(
                DiscoveryState.Testing,
                new Core.Hardware.DiscoveryProgress("Test", 0.5f, "Level 3.", Writing: true),
                [new Core.Hardware.DiscoveryCandidate(4, "Fan control at 0x2F.", "Your fan profile", "Test it again.", ["Evidence."], ["A step."], "A caution.", "On accept.", TestPassed: true)],
                ["A note."],
                new Core.Hardware.DiscoveryTestOutcome(4, true, "The fan followed.", [new("full", 5000f), new("0", null)], true),
                4,
                "An error."),
        };

        var discovery = Snapshots.Of(fake).Discovery!;

        Assert.Equal(
            (DiscoveryStateDto.Testing, new DiscoveryProgressDto("Test", 0.5f, "Level 3.", true), (int?)4, "An error."),
            (discovery.State, discovery.Progress, discovery.AcceptedCandidate, discovery.Error));
        var candidate = Assert.Single(discovery.Candidates);
        Assert.Equal(
            (4, "Fan control at 0x2F.", "Your fan profile", "Test it again.", "A caution.", "On accept.", true),
            (candidate.Index, candidate.Summary, candidate.Kind, candidate.Explanation, candidate.Caution, candidate.OnAccept, candidate.TestPassed));
        Assert.Equal(["Evidence."], candidate.Evidence);
        Assert.Equal(["A step."], candidate.TestSteps);
        Assert.Same(discovery, Snapshots.Of(fake).Discovery);
        Assert.Equal(["A note."], discovery.Notes);
        Assert.Equal((4, true, "The fan followed.", true), (discovery.LastTest!.Candidate, discovery.LastTest.Passed, discovery.LastTest.Summary, discovery.LastTest.HandedBack));
        Assert.Equal([new DiscoveryLevelSpeedDto("full", 5000f), new DiscoveryLevelSpeedDto("0", null)], discovery.LastTest.Levels);
    }

    /// <summary>The app's states and the wire's are numbered alike, so the snapshot casts one to the other.</summary>
    [Fact]
    public void DiscoveryStates_MatchTheirWireValues()
    {
        Assert.Equal(
            Enum.GetValues<DiscoveryState>().Select(state => (state.ToString(), (int)state)),
            Enum.GetValues<DiscoveryStateDto>().Select(state => (state.ToString(), (int)state)));
    }

    private FanController ControllerOf(string fanId) => app.Fans.Single(fan => fan.Id == fanId).FanController!;
}
