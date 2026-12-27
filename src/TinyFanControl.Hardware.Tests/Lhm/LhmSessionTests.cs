using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App.Tests.Control;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lhm;

[Collection<MetricsCollection>]
public sealed class LhmSessionTests
{
    private const string CaseControlId = "lhm:/lpc/nct6798d/0/control/0";

    private readonly FakeDesktop desktop = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DutyController CaseController(IHardwareSession session) =>
        session.FanControllers.OfType<DutyController>().Single(item => item.Id == CaseControlId);

    [Fact]
    public async Task OpenAsync_ReadsEveryChipOnceSoDevicesStartWithValues()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        Assert.All(desktop.Chips, chip => Assert.Equal(1, chip.Updates));
    }

    [Fact]
    public async Task Describe_HasWhatEachChipTellsButNoSerialNumbers()
    {
        desktop.Motherboard.Report = "Motherboard\r\n\r\nMotherboard Serial: 123456\r\n\r\nLpcIO\r\n\r\nChip ID: Unknown ITE with ID 0x8696";
        desktop.SuperIo.Report = "LPC Nuvoton NCT6798D";
        using var session = await desktop.Backend.OpenAsync(Token);

        var description = session.Describe();

        Assert.Contains("Chip ID: Unknown ITE with ID 0x8696", description);
        Assert.Contains("LPC Nuvoton NCT6798D", description);
        Assert.Contains("No report.", description); // the CPU's failure, which doesn't take the others' along
        Assert.DoesNotContain("Serial", description);
        Assert.All(desktop.Controls, control => Assert.Equal(0, control.Writes));
    }

    [Fact]
    public async Task Describe_SaysNothingOfAMotherboardWithoutAnUnknownChip()
    {
        desktop.Motherboard.Report = "Motherboard\r\n\r\nMotherboard Serial: 123456\r\n";
        using var session = await desktop.Backend.OpenAsync(Token);

        Assert.DoesNotContain("Serial", session.Describe());
    }

    [Fact]
    public void Describe_DoesNotWakeAGpuThatIsOff()
    {
        var gpu = new FakeHardware(HardwareType.GpuNvidia, "GeForce", "gpu-nvidia", "0") { Report = "Nvidia GPU" };
        using var session = new LhmSession([gpu], () => { }, _ => true, new ManualTime(), NullLogger.Instance);

        Assert.DoesNotContain("Nvidia GPU", session.Describe());
    }

    [Fact]
    public async Task OpenAsync_PairsEachFanWithTheControlOfTheSameNumber()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        var caseFan = session.Fans.Single(fan => fan.Id == "lhm:/lpc/nct6798d/0/fan/0");
        var pumpFan = session.Fans.Single(fan => fan.Id == "lhm:/lpc/nct6798d/0/fan/1");

        Assert.Equal("lhm:/lpc/nct6798d/0/control/0", caseFan.FanController?.Id);
        Assert.Null(pumpFan.FanController);
        Assert.Equal(
            ["lhm:/lpc/nct6798d/0/control/0", "lhm:/lpc/nct6798d/0/control/2"],
            session.FanControllers.Select(controller => controller.Id));
    }

    /// <summary>As an Aquacomputer D5 Next's: nothing would reach the fan.</summary>
    [Fact]
    public async Task OpenAsync_OffersNoControllerForAControlThatCannotBeWritten()
    {
        foreach (var sensor in desktop.Sensors)
            sensor.Control = null;

        using var session = await desktop.Backend.OpenAsync(Token);

        Assert.Empty(session.FanControllers);
        Assert.NotEmpty(session.Fans);
        Assert.All(session.Fans, fan => Assert.Null(fan.FanController));
    }

    [Fact]
    public async Task OpenAsync_DescribesDevicesByTheirChip()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        var caseFan = session.Fans.Single(fan => fan.Id == "lhm:/lpc/nct6798d/0/fan/0");
        var cpuTemperature = session.TemperatureSensors.Single(sensor => sensor.Id == "lhm:/intelcpu/0/temperature/0");

        Assert.Equal("Nuvoton NCT6798D - fan #0", caseFan.Name);
        Assert.Equal(HardwareKind.Motherboard, caseFan.HardwareKind);
        Assert.Equal("Intel Core i7", cpuTemperature.HardwareName);
        Assert.Equal(HardwareKind.Cpu, cpuTemperature.HardwareKind);
    }

    [Fact]
    public async Task OpenAsync_LeavesOutDistanceToTjMax()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        Assert.DoesNotContain(session.TemperatureSensors, sensor => sensor.Name.EndsWith("Distance to TjMax", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(session.TemperatureSensors, sensor => sensor.Id == "lhm:/intelcpu/0/temperature/1");
        Assert.Contains(session.TemperatureSensors, sensor => sensor.Id == "lhm:/intelcpu/0/temperature/3");
    }

    [Fact]
    public async Task OpenAsync_LeavesOutAChipWhoseFirstUpdateFails()
    {
        desktop.SuperIo.UpdateFailure = new IOException("The chip doesn't answer.");

        using var session = await desktop.Backend.OpenAsync(Token);
        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Empty(session.Fans);
        Assert.Empty(session.FanControllers);
        Assert.DoesNotContain(session.TemperatureSensors, sensor => sensor.Id.StartsWith("lhm:/lpc/", StringComparison.Ordinal));
        Assert.Contains(session.TemperatureSensors, sensor => sensor.Id == "lhm:/intelcpu/0/temperature/0");
        Assert.Equal(2, desktop.Cpu.Updates);
        Assert.Equal([LogLevel.Warning], desktop.Log.Levels);
    }

    [Fact]
    public async Task OpenAsync_KeepsTheChipsBelowOneWhoseFirstUpdateFails()
    {
        desktop.Motherboard.UpdateFailure = new IOException("The board doesn't answer.");

        using var session = await desktop.Backend.OpenAsync(Token);

        Assert.Contains(session.Fans, fan => fan.Id == "lhm:/lpc/nct6798d/0/fan/0");
        Assert.Equal(1, desktop.SuperIo.Updates);
    }

    [Fact]
    public async Task UpdateAsync_ReadsOnlyTheChipsOfTheDevicesInScope()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "lhm:/intelcpu/0/temperature/0" }), Token);

        Assert.Equal(2, desktop.Cpu.Updates);
        Assert.Equal(1, desktop.SuperIo.Updates);
    }

    [Fact]
    public async Task UpdateAsync_ForgetsAChipThatFailedOnceItIsOutOfScope()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        desktop.SuperIo.UpdateFailure = new IOException("The chip stopped answering.");
        await Assert.ThrowsAsync<IOException>(() => session.UpdateAsync(ReadScope.All, Token).AsTask());
        var updates = desktop.Cpu.Updates;

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "lhm:/intelcpu/0/temperature/0" }), Token);

        Assert.Equal(updates + 1, desktop.Cpu.Updates);
    }

    [Theory]
    [InlineData(HardwareType.GpuNvidia)]
    [InlineData(HardwareType.GpuAmd)]
    [InlineData(HardwareType.GpuIntel)]
    public async Task UpdateAsync_LeavesAGpuThatIsOffAlone(HardwareType type)
    {
        var gpu = new FakeHardware(type, "GPU", "gpu", "0");
        var cpu = new FakeHardware(HardwareType.Cpu, "CPU", "cpu", "0");
        cpu.AddSensor(SensorType.Temperature, "temperature", 0, 50f);
        gpu.AddSensor(SensorType.Temperature, "temperature", 0, 45f);
        var isOff = true;
        var time = new ManualTime();
        using var session = new LhmSession([gpu, cpu], () => { }, asked => asked == type && isOff, time, NullLogger.Instance);
        var sensor = session.TemperatureSensors[0];
        var opening = gpu.Updates;

        // Just off: it keeps its last reading, in case it comes back on.
        await session.UpdateAsync(ReadScope.All, Token);
        await sensor.Refresh(Token);
        Assert.False(sensor.IsAsleep);
        Assert.Equal(45f, sensor.CurrentTemperature);

        time.Advance(TimeSpan.FromSeconds(11));
        await session.UpdateAsync(ReadScope.All, Token);
        await sensor.Refresh(Token);
        Assert.True(sensor.IsAsleep);
        Assert.Null(sensor.CurrentTemperature);
        Assert.Equal(opening, gpu.Updates);
        Assert.Equal(3, cpu.Updates);

        isOff = false;
        await session.UpdateAsync(ReadScope.All, Token);
        await sensor.Refresh(Token);
        Assert.False(sensor.IsAsleep);
        Assert.Equal(45f, sensor.CurrentTemperature);
        Assert.Equal(opening + 1, gpu.Updates);
    }

    [Theory]
    [InlineData(2, 45f)]
    [InlineData(10, null)]
    public async Task UpdateAsync_KeepsOnlyReadingsStillValidWhenTheGpuWentOff(int secondsMissing, float? expected)
    {
        var gpu = new FakeHardware(HardwareType.GpuNvidia, "GPU", "gpu", "0");
        var core = gpu.AddSensor(SensorType.Temperature, "temperature", 0, 45f);
        var isOff = false;
        var time = new ManualTime();
        using var session = new LhmSession([gpu], () => { }, _ => isOff, time, NullLogger.Instance);
        var sensor = session.TemperatureSensors[0];

        core.GetsNothing = true;
        await session.UpdateAsync(ReadScope.All, Token);

        isOff = true;
        time.Advance(TimeSpan.FromSeconds(secondsMissing));
        await session.UpdateAsync(ReadScope.All, Token);
        time.Advance(TimeSpan.FromSeconds(9));
        await session.UpdateAsync(ReadScope.All, Token);
        await sensor.Refresh(Token);
        Assert.False(sensor.IsAsleep);
        Assert.Equal(expected, sensor.CurrentTemperature);

        isOff = false;
        time.Advance(TimeSpan.FromMinutes(30));
        await session.UpdateAsync(ReadScope.All, Token);
        await sensor.Refresh(Token);
        Assert.Equal(expected, sensor.CurrentTemperature);

        core.GetsNothing = false;
        await session.UpdateAsync(ReadScope.All, Token);
        await sensor.Refresh(Token);
        Assert.Equal(45f, sensor.CurrentTemperature);
    }

    [Fact]
    public async Task UpdateAsync_DoesNotReadForADistanceToTjMaxAlone()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "lhm:/intelcpu/0/temperature/2" }), Token);

        Assert.Equal(1, desktop.Cpu.Updates);
    }

    [Fact]
    public async Task UpdateAsync_RecordsOneUpdatePerChipInScope()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        using var listener = new HardwareUpdateListener();

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "lhm:/intelcpu/0/temperature/0", "lhm:/intelcpu/0/temperature/1" }), Token);
        Assert.Equal(new Dictionary<string, long> { ["/intelcpu/0"] = 1 }, listener.Updates);

        await session.UpdateAsync(ReadScope.All, Token);
        Assert.Equal(new Dictionary<string, long> { ["/intelcpu/0"] = 2, ["/lpc/nct6798d/0"] = 1 }, listener.Updates);
    }

    [Fact]
    public async Task UpdateAsync_AllocatesNothingWhenNobodyListens()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        await session.UpdateAsync(ReadScope.All, Token);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var update = session.UpdateAsync(ReadScope.All, Token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await update;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public async Task SetDutyAsync_ReadsNoChip()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        var controller = session.FanControllers.OfType<DutyController>().Single(item => item.Id == "lhm:/lpc/nct6798d/0/control/0");
        var updates = desktop.Chips.Select(chip => chip.Updates).ToArray();

        await controller.AcquireAsync(Token);
        await controller.SetDutyAsync(50, Token);

        Assert.Equal(updates, desktop.Chips.Select(chip => chip.Updates));
    }

    [Fact]
    public async Task UpdateAsync_ReadsTheChipOfAControllerInScope()
    {
        using var session = await desktop.Backend.OpenAsync(Token);

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { CaseControlId }), Token);

        Assert.Equal(2, desktop.SuperIo.Updates);
        Assert.Equal(1, desktop.Cpu.Updates);
    }

    [Fact]
    public async Task ReadBackAsync_GivesTheControlsValueOnlyAfterAnUpdateThatReadItsChip()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        var controller = CaseController(session);

        Assert.Null(await controller.ReadBackAsync(Token));

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { CaseControlId }), Token);
        Assert.Equal(40f, await controller.ReadBackAsync(Token));

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "lhm:/intelcpu/0/temperature/0" }), Token);
        Assert.Null(await controller.ReadBackAsync(Token));
    }

    [Fact]
    public async Task ReadBackAsync_GivesNothingForAGpuThatIsOff()
    {
        var gpu = new FakeHardware(HardwareType.GpuNvidia, "GPU", "gpu-nvidia", "0");
        gpu.AddSensor(SensorType.Control, "control", 0, 45f);
        using var session = new LhmSession([gpu], () => { }, _ => true, new ManualTime(), NullLogger.Instance);
        var controller = (DutyController)session.FanControllers[0];

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Null(await controller.ReadBackAsync(Token));
    }

    [Fact]
    public async Task SetDutyAsync_WritesADutyTheControlAlreadyHoldsToTheChipAgain()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        var controller = CaseController(session);
        var control = desktop.Controls.Single(item => item.Identifier.ToString() == "/lpc/nct6798d/0/control/0");
        await controller.AcquireAsync(Token);

        await controller.SetDutyAsync(50, Token);
        await controller.SetDutyAsync(50, Token);
        await controller.SetDutyAsync(50, Token);

        // The takeover writes what the control held first. Each later write differs from the one before by a float
        // step, so it reaches the chip, and it truncates to the same register value.
        Assert.Equal(4, control.ChipWrites.Count);
        Assert.All(control.ChipWrites.Skip(1), value => Assert.Equal((byte)(50f * 2.55f), (byte)(value * 2.55f)));
    }

    [Fact]
    public async Task ReleaseAsync_ReachesTheChipAgainAfterItFailed()
    {
        using var session = await desktop.Backend.OpenAsync(Token);
        var controller = CaseController(session);
        var control = desktop.Controls.Single(item => item.Identifier.ToString() == "/lpc/nct6798d/0/control/0");
        await controller.AcquireAsync(Token);
        await controller.SetDutyAsync(50, Token);

        control.ReleaseFailure = new IOException("The device didn't answer.");
        await Assert.ThrowsAsync<IOException>(() => controller.ReleaseAsync(Token));
        await Assert.ThrowsAsync<IOException>(() => controller.ReleaseAsync(Token));
        Assert.Equal(0, control.Releases);

        control.ReleaseFailure = null;
        await controller.ReleaseAsync(Token);
        await controller.ReleaseAsync(Token);

        Assert.Equal(1, control.Releases);
        Assert.Equal(ControlMode.Default, control.ControlMode);
        Assert.All(control.ChipWrites.Skip(1), value => Assert.Equal(50f, value)); // no other speed meanwhile
    }

    [Fact]
    public async Task OpenAsync_TakesTheLowestDutyTheControlAccepts()
    {
        desktop.Controls.Single(item => item.Identifier.ToString() == "/lpc/nct6798d/0/control/0").MinSoftwareValue = 30f;
        desktop.Controls.Single(item => item.Identifier.ToString() == "/lpc/nct6798d/0/control/2").MinSoftwareValue = float.NaN;
        using var session = await desktop.Backend.OpenAsync(Token);

        var controllers = session.FanControllers.Cast<DutyController>().ToArray();

        Assert.Equal([30f, 0f], controllers.Select(controller => controller.MinPercent));
        Assert.All(controllers, controller => Assert.Equal(100f, controller.MaxPercent));
    }

    [Fact]
    public async Task Dispose_ClosesTheHardwareOnce()
    {
        var session = await desktop.Backend.OpenAsync(Token);

        session.Dispose();
        session.Dispose();

        Assert.Equal(1, desktop.Closes);
    }

    [Fact]
    public async Task DisposedSession_RefusesToWriteToItsControllers()
    {
        var session = await desktop.Backend.OpenAsync(Token);
        var controller = session.FanControllers.OfType<DutyController>().Single(item => item.Id == "lhm:/lpc/nct6798d/0/control/0");
        var control = desktop.Controls.Single(item => item.Identifier.ToString() == "/lpc/nct6798d/0/control/0");
        await controller.AcquireAsync(Token);
        var writes = control.Writes;

        session.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => controller.SetDutyAsync(50, Token));
        Assert.Equal(writes, control.Writes);
    }
}
