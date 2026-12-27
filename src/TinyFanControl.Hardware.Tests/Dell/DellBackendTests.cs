using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Dell;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Dell;

public sealed class DellBackendTests : IDisposable
{
    private const int Off = 0;
    private const int Low = 1;

    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeDell device = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(markPath);

    [Theory]
    [InlineData("Dell Inc.", "XPS 15 9500", ProbeResult.Supported)]
    [InlineData("Dell Inc.", "XPS 15 9510", ProbeResult.Experimental)]
    [InlineData("LENOVO", "XPS 15 9500", ProbeResult.Unsupported)]
    [InlineData("", "", ProbeResult.Unsupported)]
    public void Probe_SupportsOnlyTheDellItWasTestedOn(string manufacturer, string product, ProbeResult expected)
    {
        var backend = Backend(FakeDell.Machine with { Manufacturer = manufacturer, Product = product });

        Assert.Equal(expected, backend.Probe().Result);
    }

    [Fact]
    public void Probe_SupportsAnotherDellOnceTheUserAllowsIt()
    {
        var backend = Backend(FakeDell.Machine with { Product = "XPS 15 9510" }, new ExperimentalOptions { Experimental = true });

        Assert.Equal(ProbeResult.Supported, backend.Probe().Result);
    }

    [Fact]
    public void Probe_IsUnsupportedWithoutTheFirmwareInterfaces()
    {
        var backend = new DellBackend(new ExperimentalOptions(), markPath, FakeDell.Machine, () => null);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
    }

    [Fact]
    public async Task OpenAsync_NamesTheDevicesTheFirmwareLists()
    {
        using var session = await Backend().OpenAsync(Token);

        Assert.Equal(["XPS 15 9500 - CPU fan", "XPS 15 9500 - GPU fan"], session.Fans.Select(fan => fan.Name));
        Assert.Equal(
            ["CPU", "Memory", "Ambient 1", "Other 1", "Storage", "Ambient 2", "Other 2", "Ambient 3", "Ambient 4", "Other 3", "GPU"],
            session.TemperatureSensors.Select(sensor => sensor.Name.Replace("XPS 15 9500 - ", "")));
    }

    [Theory]
    [InlineData(0x10A3u, 0u, "04000000A3100000" + "0400000000000000" + "0400000000000000" + "0400000000000000")]
    [InlineData(0x01A3u, 0x0201u, "04000000A3010000" + "0400000001020000" + "0400000000000000" + "0400000000000000")]
    public void WriteRequest_LaysACommandOutAsTheFirmwareTakesIt(uint command, uint argument, string expected)
    {
        Span<byte> request = stackalloc byte[DellWmi.RequestSize];
        DellWmi.WriteRequest(request, command, argument);

        Assert.Equal(expected, Convert.ToHexString(request));
    }

    [Theory]
    [InlineData("0400000039000000", 57u)]
    [InlineData("0400000000000000", 0u)]
    [InlineData("04000000FFFF0000", null)]
    [InlineData("04000000A3100000", null)]
    public void Decode_ReadsNothingFromACommandTheFirmwareRefuses(string response, uint? expected) =>
        Assert.Equal(expected, DellWmi.Decode(0x10A3, Convert.FromHexString(response)));

    [Fact]
    public void WriteThermalRequest_LaysACallOutAsTheFirmwareTakesIt()
    {
        Span<byte> request = stackalloc byte[DellWmi.ThermalRequestSize];
        DellWmi.WriteThermalRequest(request, operation: 0, argument: 0);

        Assert.Equal("11001300" + "00000000" + new string('0', 72), Convert.ToHexString(request));
    }

    [Fact]
    public void DecodeThermal_ReadsARecordedResponse()
    {
        var response = Convert.FromHexString("1100130000000000000000000000000000000000000000000F00000001000000000000000000000000000000");

        Assert.Equal(new ThermalModes(Supported: 0xF, Current: 1, AcousticMode: 0), DellWmi.DecodeThermal(response));
    }

    [Fact]
    public async Task OpenAsync_WithOnlyUnknownThermalModes_OffersNoProfiles()
    {
        device.Modes = new ThermalModes(Supported: 0x10, Current: 0x10, AcousticMode: 0);

        using var session = await Backend().OpenAsync(Token);

        Assert.Empty(session.ThermalProfiles);
        Assert.NotEmpty(session.Fans);
    }

    [Fact]
    public async Task UpdateAsync_IgnoresATemperatureNoSensorHas()
    {
        using var session = await Backend().OpenAsync(Token);
        device.Temperature = 0x99;

        await session.UpdateAsync(ReadScope.All, Token);
        await session.TemperatureSensors[0].Refresh(Token);

        Assert.Null(session.TemperatureSensors[0].CurrentTemperature);
    }

    [Fact]
    public async Task Controllers_DriveTheirFansApart()
    {
        using var session = await Backend().OpenAsync(Token);

        await DriveAsync(session.FanControllers[0], Low);
        await DriveAsync(session.FanControllers[1], Off);

        Assert.False(device.FirmwareRunsFans);
        Assert.Equal([1u, 0u], device.Levels);
    }

    [Fact]
    public async Task Acquire_RunsTheFanNobodyDrivesAtItsHighest()
    {
        using var session = await Backend().OpenAsync(Token);

        await DriveAsync(session.FanControllers[0], Off);

        Assert.Equal([0u, 2u], device.Levels);
    }

    [Fact]
    public async Task Release_RunsTheFanAtItsHighestWhileTheOtherIsDriven()
    {
        using var session = await Backend().OpenAsync(Token);
        await DriveAsync(session.FanControllers[0], Low);
        await DriveAsync(session.FanControllers[1], Low);

        await session.FanControllers[0].ReleaseAsync(Token);

        Assert.False(device.FirmwareRunsFans);
        Assert.Equal([2u, 1u], device.Levels);

        await session.FanControllers[1].ReleaseAsync(Token);

        Assert.True(device.FirmwareRunsFans);
    }

    [Fact]
    public async Task Acquire_FailsWhenTheFirmwareKeepsItsFans()
    {
        device.KeepsFans = true;
        using var session = await Backend().OpenAsync(Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.FanControllers[0].AcquireAsync(Token));

        Assert.False(session.FanControllers[0].IsAcquired);
    }

    [Fact]
    public async Task ThermalProfiles_AreTheOnesTheFirmwareHas()
    {
        device.Modes = new ThermalModes(Supported: 0b0101, Current: 1, AcousticMode: 0);
        using var session = await Backend().OpenAsync(Token);

        Assert.Equal(["Quiet", "Balanced"], Assert.Single(session.ThermalProfiles).Profiles.Select(profile => profile.Name));
    }

    [Fact]
    public async Task ThermalProfiles_AreMissingWhenTheFirmwareRefuses()
    {
        device.Modes = null;
        using var session = await Backend().OpenAsync(Token);

        Assert.Empty(session.ThermalProfiles);
    }

    [Fact]
    public async Task SelectProfile_KeepsTheAcousticMode()
    {
        device.Modes = new ThermalModes(Supported: 0xF, Current: 1, AcousticMode: 1);
        using var session = await Backend().OpenAsync(Token);

        await Assert.Single(session.ThermalProfiles).SelectAsync("dell-wmi:profile/quiet", Token);

        Assert.Equal(new ThermalModes(Supported: 0xF, Current: 4, AcousticMode: 1), device.Modes);
    }

    private static async Task DriveAsync(FanController controller, int level)
    {
        await controller.AcquireAsync(Token);
        await Assert.IsType<LevelController>(controller).SetLevelAsync(level, Token);
    }

    private DellBackend Backend(MachineIdentity? machine = null, ExperimentalOptions? options = null) =>
        new(options ?? new ExperimentalOptions(), markPath, machine ?? FakeDell.Machine, () => device);
}
