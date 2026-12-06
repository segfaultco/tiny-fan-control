using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.Hardware.Simulation;
using Xunit;

namespace FanControl.Hardware.Tests;

public sealed class SimulatedSessionTests
{
    private static readonly FirmwareCurveTable Table = new([20, 30, 40, 50, 60, 70, 80]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenAsync_GivesEachFanTheControllerOfItsKind()
    {
        using var session = await SimulatedBackend.CreateShowcase().OpenAsync(Token);

        Assert.IsType<DutyController>(ControllerOf(session, "case"));
        Assert.IsType<LevelController>(ControllerOf(session, "cpu-fan"));
        Assert.IsType<FirmwareCurveController>(ControllerOf(session, "gpu-fan"));
        Assert.IsType<BoostController>(ControllerOf(session, "exhaust"));
        Assert.Null(ControllerOf(session, "pump"));
    }

    [Fact]
    public async Task Writes_AreRefusedByTheFirmwareInAuto()
    {
        var backend = new SimulatedBackend([], [new SimulatedFan("cpu-fan") { Control = SimulatedControl.Levels }]);
        using var session = await backend.OpenAsync(Token);
        var controller = (LevelController)ControllerOf(session, "cpu-fan")!;

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetLevelHandler(1, Token));

        Assert.Equal(0, backend.Writes);
    }

    [Fact]
    public async Task ReleaseAllAsync_AfterACrashedRunHandsTheFansBack()
    {
        var backend = SimulatedBackend.CreateShowcase();
        var crashed = await backend.OpenAsync(Token);
        foreach (var controller in crashed.FanControllers)
        {
            await controller.AcquireAsync(Token);
            await WriteOutputAsync(controller);
        }

        Assert.All(backend.Fans.Where(fan => fan.Control != SimulatedControl.None), fan => Assert.False(fan.IsAuto));

        // No dispose and no release: the first run crashed with its fans still driven.
        using var restarted = await backend.OpenAsync(Token);
        await restarted.ReleaseAllAsync(Token);

        Assert.All(backend.Fans, fan =>
        {
            Assert.True(fan.IsAuto);
            Assert.Null(fan.Percent);
            Assert.Null(fan.Level);
            Assert.Null(fan.Table);
        });
    }

    [Fact]
    public async Task UploadAsync_ReadsTheTableBack()
    {
        var backend = SimulatedBackend.CreateShowcase();
        using var session = await backend.OpenAsync(Token);
        var controller = (FirmwareCurveController)ControllerOf(session, "gpu-fan")!;
        await controller.AcquireAsync(Token);

        await controller.UploadAsync(Table, Token);

        var fan = backend.Fans.Single(candidate => candidate.LocalId == "gpu-fan");
        Assert.Equal(Table, fan.Table);
        Assert.Equal(fan.Table, controller.UploadedTable);
    }

    [Fact]
    public async Task CreateShowcase_HasEveryKindAndThreeProfiles()
    {
        var backend = SimulatedBackend.CreateShowcase();
        using var session = await backend.OpenAsync(Token);

        Assert.Equal(4, session.FanControllers.Select(controller => controller.GetType()).Distinct().Count());

        var profileControl = Assert.Single(session.ThermalProfiles);
        Assert.Equal(["Quiet", "Balanced", "Performance"], profileControl.Profiles.Select(profile => profile.Name));

        await session.UpdateAsync(ReadScope.All, Token);
        await profileControl.Refresh(Token);
        Assert.Equal("sim:profile/balanced", profileControl.ActiveProfileId);
    }

    private static FanController? ControllerOf(IHardwareSession session, string localId) =>
        session.Fans.Single(fan => fan.Id == $"sim:{localId}").FanController;

    /// <summary>Writes a fixed output to <paramref name="controller"/>, whatever its kind.</summary>
    private static Task WriteOutputAsync(FanController controller) => controller switch
    {
        DutyController duty => duty.SetDutyAsync(50f, Token),
        BoostController boost => boost.SetBoostAsync(25f, Token),
        LevelController level => level.SetLevelAsync(1, Token),
        FirmwareCurveController curve => curve.UploadAsync(Table, Token),
        _ => throw new ArgumentException($"Unknown fan controller kind: {controller.GetType().Name}.", nameof(controller)),
    };
}
