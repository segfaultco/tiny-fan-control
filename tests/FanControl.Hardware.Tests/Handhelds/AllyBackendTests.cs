using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.Hardware.Handhelds;
using FanControl.Hardware.Handhelds.Asus;
using Xunit;

namespace FanControl.Hardware.Tests.Handhelds;

public sealed class AllyBackendTests : IDisposable
{
    private static readonly FirmwareCurveTable Ramp = new([0, 10, 20, 30, 40, 50, 60, 99]);

    private readonly string markPath = Path.GetTempFileName();
    private readonly FakeAlly device = new();

    public AllyBackendTests() => File.Delete(markPath);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(markPath);

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "RC71L", ProbeResult.Supported)]
    [InlineData("ASUSTeK COMPUTER INC.", "RC72LA", ProbeResult.Supported)]
    [InlineData("ASUSTeK COMPUTER INC.", "RC73XA", ProbeResult.Unsupported)]
    [InlineData("ASUSTeK COMPUTER INC.", "G513RM", ProbeResult.Unsupported)]
    [InlineData("LENOVO", "RC71L", ProbeResult.Unsupported)]
    [InlineData("", "", ProbeResult.Unsupported)]
    public void Probe_KnowsTheAllyAndAllyX(string manufacturer, string board, ProbeResult expected)
    {
        var backend = Backend(FakeAlly.Machine with { Manufacturer = manufacturer, Board = board });

        Assert.Equal(expected, backend.Probe().Result);
    }

    [Fact]
    public void Probe_StaysExperimentalUntilTheUserAllowsIt()
    {
        var backend = new AllyBackend(new HandheldOptions(), markPath, FakeAlly.Machine, () => throw new InvalidOperationException("Opened."));

        var probe = backend.Probe();

        Assert.Equal(ProbeResult.Experimental, probe.Result);
        Assert.Contains("FanControl:Backends:asus-atk:Experimental", probe.Reason);
    }

    [Fact]
    public void Probe_IsUnsupportedWithoutTheDriver()
    {
        var backend = new AllyBackend(new HandheldOptions { Experimental = true }, markPath, FakeAlly.Machine, () => null);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
    }

    [Fact]
    public void Request_LaysACallOutAsTheDriverTakesIt()
    {
        Assert.Equal(
            "44535453" + "08000000" + "94001200" + "00000000",
            Convert.ToHexString(AtkAcpi.Request(AtkAcpi.ReadMethod, 0x00120094, new byte[4])));
        Assert.Equal(
            "44455653" + "14000000" + "24001100" + "1E28323C46505A64" + "000A141E28323C63",
            Convert.ToHexString(AtkAcpi.Request(AtkAcpi.WriteMethod, FakeAlly.CpuFanCurve, AllyFanCurve.Encode(Ramp))));
    }

    [Theory]
    [InlineData(0x00010037u, 0x37)]
    [InlineData(0x00010000u, 0)]
    [InlineData(0x0000FFFFu, null)]
    [InlineData(0u, null)]
    [InlineData(0xFFFFFFFEu, null)]
    public void Decode_ReadsNothingFromADeviceTheFirmwareDoesNotHave(uint response, int? expected) =>
        Assert.Equal(expected, AtkAcpi.Decode(response));

    [Theory]
    [InlineData(0, 0f)]
    [InlineData(35, 3500f)]
    [InlineData(655, null)]
    public async Task UpdateAsync_IgnoresTheSpeedABusyFirmwareGives(int reading, float? expected)
    {
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);
        device.FanSpeed = reading;

        await session.UpdateAsync(ReadScope.All, Token);
        await session.Fans[0].Refresh(Token);

        Assert.Equal(expected, session.Fans[0].CurrentSpeed);
    }

    [Fact]
    public async Task Release_SelectsTheModeLastSelectedHere()
    {
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);
        await Assert.Single(session.ThermalProfiles).SelectAsync("asus-atk:profile/silent", Token);
        await DriveAsync(session.FanControllers[0]);

        await session.ReleaseAllAsync(Token);

        Assert.Empty(device.Curves);
        Assert.Equal([2u, 2u], device.SelectedModes);
    }

    [Fact]
    public async Task Release_LeavesTheModeAloneWhenNoFanWasDriven()
    {
        device.Mode = 1;
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);

        await session.ReleaseAllAsync(Token);

        Assert.Equal(1u, device.Mode);
        Assert.Empty(device.SelectedModes);
    }

    /// <summary>The firmware can only drop both fans' curves, so the other fan has to get its own back.</summary>
    [Fact]
    public async Task Release_LetsTheOtherFanBeDrivenAgain()
    {
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);
        var (cpu, gpu) = (session.FanControllers[0], session.FanControllers[1]);
        await DriveAsync(cpu);
        await DriveAsync(gpu);

        await cpu.ReleaseAsync(Token);
        Assert.Empty(device.Curves);

        await DriveAsync(gpu);
        Assert.Equal([FakeAlly.GpuFanCurve], device.Curves.Keys);

        await session.ReleaseAllAsync(Token);
        Assert.Empty(device.Curves);
    }

    private static async Task DriveAsync(FanController controller)
    {
        await controller.AcquireAsync(Token);
        await Assert.IsType<FirmwareCurveController>(controller).UploadAsync(Ramp, Token);
    }

    private AllyBackend Backend(MachineIdentity machine) =>
        new(new HandheldOptions { Experimental = true }, markPath, machine, () => device);
}
