using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Framework;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Framework;

public sealed class FrameworkBackendTests : IDisposable
{
    private static readonly ExperimentalOptions Allowed = new() { Experimental = true };

    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    private FakeFramework device = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(markPath);

    [Theory]
    [InlineData("Framework", false, ProbeResult.Experimental)]
    [InlineData("Framework", true, ProbeResult.Supported)]
    [InlineData("LENOVO", true, ProbeResult.Unsupported)]
    [InlineData("", true, ProbeResult.Unsupported)]
    public void Probe_OpensAFrameworkOnlyOnceTheUserAllowsIt(string manufacturer, bool allowed, ProbeResult expected)
    {
        var backend = Backend(FakeFramework.Machine with { Manufacturer = manufacturer }, new ExperimentalOptions { Experimental = allowed });

        Assert.Equal(expected, backend.Probe().Result);
        Assert.Equal(0, device.Writes);
    }

    [Fact]
    public void Probe_IsUnsupportedWithoutTheDriver()
    {
        var backend = new FrameworkBackend(Allowed, markPath, FakeFramework.Machine, () => null);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
    }

    [Fact]
    public async Task OpenAsync_NamesTheSensorsTheControllerLists()
    {
        using var session = await Backend().OpenAsync(Token);

        Assert.Equal(["Laptop 13 (AMD Ryzen 7040Series) - Fan"], session.Fans.Select(fan => fan.Name));
        Assert.Equal(
            ["F75303_Local", "F75303_CPU", "F75303_DDR", "APU"],
            session.TemperatureSensors.Select(sensor => sensor.Name.Replace("Laptop 13 (AMD Ryzen 7040Series) - ", "")));
        Assert.Equal(
            [HardwareKind.Motherboard, HardwareKind.Cpu, HardwareKind.Motherboard, HardwareKind.Cpu],
            session.TemperatureSensors.Select(sensor => sensor.HardwareKind));
        Assert.Equal(
            ["framework-ec:temperature/0", "framework-ec:temperature/1", "framework-ec:temperature/2", "framework-ec:temperature/4"],
            session.TemperatureSensors.Select(sensor => sensor.Id));
    }

    [Fact]
    public async Task OpenAsync_NumbersASensorTheControllerDoesNotName()
    {
        device.SetTemperature(5, 30);

        using var session = await Backend().OpenAsync(Token);

        Assert.EndsWith(" - Sensor 5", session.TemperatureSensors[^1].Name);
        Assert.Equal(HardwareKind.Other, session.TemperatureSensors[^1].HardwareKind);
    }

    [Fact]
    public async Task OpenAsync_ReadsTheSecondBankOfSensorsOnlyFromThermalVersion2()
    {
        device.AddSensor(17, "Battery", type: 3, celsius: 31);
        using (var session = await Backend().OpenAsync(Token))
            Assert.Contains(session.TemperatureSensors, sensor => sensor.Id == "framework-ec:temperature/17");

        device.SetMemory(0x23, 1);
        using (var session = await Backend().OpenAsync(Token))
            Assert.DoesNotContain(session.TemperatureSensors, sensor => sensor.Id == "framework-ec:temperature/17");
    }

    [Fact]
    public async Task Refresh_GivesNoReadingBeforeTheFirstUpdate()
    {
        using var session = await Backend().OpenAsync(Token);

        await session.TemperatureSensors[0].Refresh(Token);
        await session.Fans[0].Refresh(Token);

        Assert.Null(session.TemperatureSensors[0].CurrentTemperature);
        Assert.Null(session.Fans[0].CurrentSpeed);
    }

    [Fact]
    public async Task UpdateAsync_ReadsKelvinLess200AndRpm()
    {
        using var session = await Backend().OpenAsync(Token);
        device.SetTemperatureByte(1, 0x80);
        device.SetFanSpeed(0, 3150);

        await session.UpdateAsync(ReadScope.All, Token);
        await session.TemperatureSensors[1].Refresh(Token);
        await session.Fans[0].Refresh(Token);

        Assert.Equal(0x80 + 200 - 273.15f, session.TemperatureSensors[1].CurrentTemperature!.Value, 0.01f);
        Assert.Equal(3150f, session.Fans[0].CurrentSpeed);
    }

    [Theory]
    [InlineData(0xFC)]
    [InlineData(0xFD)]
    [InlineData(0xFE)]
    [InlineData(0xFF)]
    public async Task UpdateAsync_GivesNoTemperatureForAStatus(byte status)
    {
        using var session = await Backend().OpenAsync(Token);
        device.SetTemperatureByte(0, status);

        await session.UpdateAsync(ReadScope.All, Token);
        await session.TemperatureSensors[0].Refresh(Token);

        Assert.Null(session.TemperatureSensors[0].CurrentTemperature);
    }

    [Fact]
    public async Task UpdateAsync_ReadsAStalledFanAsStopped()
    {
        using var session = await Backend().OpenAsync(Token);
        device.SetFanSpeed(0, 0xFFFE);

        await session.UpdateAsync(ReadScope.All, Token);
        await session.Fans[0].Refresh(Token);

        Assert.Equal(0f, session.Fans[0].CurrentSpeed);
    }

    [Fact]
    public async Task Controllers_DriveEachFanAloneWithVersion1()
    {
        device = new FakeFramework(fans: 2);
        using var session = await Backend().OpenAsync(Token);
        var second = Assert.IsType<DutyController>(session.FanControllers[1]);

        await second.AcquireAsync(Token);
        await second.SetDutyAsync(35, Token);

        Assert.Equal([null, 35], device.Duty.Take(2));
        Assert.Equal([true, false], device.Auto.Take(2));
        var duty = device.Commands.Last();
        Assert.Equal((CrosEcCommands.SetFanDuty, (byte)1), (duty.Command, duty.Version));
        Assert.Equal(new byte[] { 35, 0, 0, 0, 1, 0, 0, 0 }, duty.Request);

        await second.ReleaseAsync(Token);

        var release = device.Commands.Last();
        Assert.Equal((CrosEcCommands.AutomaticFanControl, (byte)1, "01"), (release.Command, release.Version, Convert.ToHexString(release.Request)));
        Assert.All(device.Auto, Assert.True);
    }

    [Fact]
    public async Task Release_HandsBackEveryFanOnceAfterACrash()
    {
        device = new FakeFramework(fans: 2);
        var crashed = await Backend().OpenAsync(Token);
        await crashed.FanControllers[0].AcquireAsync(Token);
        await ((DutyController)crashed.FanControllers[0]).SetDutyAsync(80, Token);

        // The process died with the first fan driven; the next run releases both, the first at startup.
        using var restarted = await Backend().OpenAsync(Token);
        await FanController.ReleaseAllAsync(restarted.FanControllers, Token);
        var writes = device.Writes;
        await FanController.ReleaseAllAsync(restarted.FanControllers, Token);

        Assert.Equal(
            ["00", "01"],
            device.Commands.Where(command => command.Command == CrosEcCommands.AutomaticFanControl).Select(command => Convert.ToHexString(command.Request)));
        Assert.All(device.Auto, Assert.True);
        Assert.Equal(writes, device.Writes);
        Assert.False(File.Exists(markPath));
    }

    [Fact]
    public async Task Controllers_UseTheAllFansCommandsForASingleFan()
    {
        device.DutyVersions = device.AutoVersions = 0b01;
        using var session = await Backend().OpenAsync(Token);
        var controller = Assert.IsType<DutyController>(Assert.Single(session.FanControllers));

        await controller.AcquireAsync(Token);
        await controller.SetDutyAsync(60, Token);
        await controller.ReleaseAsync(Token);

        Assert.Equal(
            [(CrosEcCommands.SetFanDuty, (byte)0, "3C000000"), (CrosEcCommands.AutomaticFanControl, (byte)0, "")],
            device.Commands.Where(command => command.Command is CrosEcCommands.SetFanDuty or CrosEcCommands.AutomaticFanControl)
                .Select(command => (command.Command, command.Version, Convert.ToHexString(command.Request))));
    }

    [Fact]
    public async Task Fans_AreOnlyReadWhenTheControllerDrivesThemAllAtOnce()
    {
        device = new FakeFramework(fans: 2) { DutyVersions = 0b11, AutoVersions = 0b01 };

        using var session = await Backend().OpenAsync(Token);

        Assert.Equal(2, session.Fans.Count);
        Assert.Empty(session.FanControllers);
        Assert.Contains("read only", session.Describe());
    }

    [Fact]
    public async Task Controllers_SayWhenTheControllerRefusesADuty()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = Assert.IsType<DutyController>(Assert.Single(session.FanControllers));
        await controller.AcquireAsync(Token);
        device.DutyVersions = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetDutyAsync(50, Token));
    }

    [Fact]
    public async Task OpenAsync_RefusesAControllerWithoutItsMemoryMap()
    {
        device.SetMemory(0x20, 0);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Backend().OpenAsync(Token));
        Assert.Equal(1, device.Disposals);
    }

    [Fact]
    public async Task OpenAsync_WritesNothing()
    {
        using var session = await Backend().OpenAsync(Token);
        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(0, device.Writes);
    }

    private FrameworkBackend Backend(MachineIdentity? machine = null, ExperimentalOptions? options = null) =>
        new(options ?? Allowed, markPath, machine ?? FakeFramework.Machine, () => device);
}
