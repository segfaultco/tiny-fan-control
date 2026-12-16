using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Simulation;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Simulation;

[Collection<MetricsCollection>]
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
    public async Task UpdateAsync_RecordsOneUpdateOfTheWholeMachine()
    {
        using var session = await SimulatedBackend.CreateShowcase().OpenAsync(Token);
        using var listener = new HardwareUpdateListener();

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(new Dictionary<string, long> { ["sim"] = 1 }, listener.Updates);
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
}
