using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Asus;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Asus;

public sealed class AllyBackendTests : IDisposable
{
    private static readonly FirmwareCurveTable Ramp = new([0, 10, 20, 30, 40, 50, 60, 99]);

    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeAlly device = new();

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
        var backend = new AllyBackend(new ExperimentalOptions(), markPath, FakeAlly.Machine, () => throw new InvalidOperationException("Opened."));

        var probe = backend.Probe();

        Assert.Equal(ProbeResult.Experimental, probe.Result);
        Assert.Contains("TinyFanControl:Backends:asus-atk:Experimental", probe.Reason);
    }

    [Fact]
    public void Probe_IsUnsupportedWithoutTheDriver()
    {
        var backend = new AllyBackend(new ExperimentalOptions { Experimental = true }, markPath, FakeAlly.Machine, () => null);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
    }

    [Fact]
    public void WriteRequest_LaysACallOutAsTheDriverTakesIt()
    {
        var read = new byte[16];
        AtkAcpi.WriteRequest(read, AtkAcpi.ReadMethod, 0x00120094, new byte[4]);
        Assert.Equal("44535453" + "08000000" + "94001200" + "00000000", Convert.ToHexString(read));

        var write = new byte[28];
        AtkAcpi.WriteRequest(write, AtkAcpi.WriteMethod, FakeAlly.CpuFanCurve, AllyFanCurve.Encode(Ramp));
        Assert.Equal("44455653" + "14000000" + "24001100" + "1E28323C46505A64" + "000A141E28323C63", Convert.ToHexString(write));
    }

    [Theory]
    [InlineData(0x00010037u, 0x37)]
    [InlineData(0x00010000u, 0)]
    [InlineData(0x0000FFFFu, null)]
    [InlineData(0u, null)]
    [InlineData(0xFFFFFFFEu, null)]
    [InlineData(0x80000000u, null)]
    [InlineData(0x80000037u, null)]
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

        await session.FanControllers[0].ReleaseAsync(Token);

        Assert.Empty(device.Curves);
        Assert.Equal([2u, 2u], device.SelectedModes);
    }

    [Fact]
    public async Task Release_LeavesTheModeAloneWhenNoFanWasDriven()
    {
        device.Mode = 1;
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);

        await session.FanControllers[0].ReleaseAsync(Token);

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

        await gpu.ReleaseAsync(Token);
        Assert.Empty(device.Curves);
    }

    [Fact]
    public async Task Release_LeavesTheOtherFansCurveAloneWhenTheFanIsNotDriven()
    {
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);
        var (cpu, gpu) = (session.FanControllers[0], session.FanControllers[1]);
        await DriveAsync(cpu);
        await cpu.ReleaseAsync(Token);
        await DriveAsync(gpu);

        await cpu.ReleaseAsync(Token);

        Assert.Equal([FakeAlly.GpuFanCurve], device.Curves.Keys);

        await gpu.ReleaseAsync(Token);
        Assert.Empty(device.Curves);
    }

    /// <summary>The mark doesn't say which fan the crashed run drove, so releasing either one has to drop the curves.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Release_DropsTheCurveACrashedRunLeftOnEitherFan(int released)
    {
        using (var crashed = await Backend(FakeAlly.Machine).OpenAsync(Token))
            await DriveAsync(crashed.FanControllers[1]);

        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);
        await session.FanControllers[released].ReleaseAsync(Token);

        Assert.Empty(device.Curves);
        Assert.False(File.Exists(markPath));
    }

    [Fact]
    public async Task Release_TriesAgainToClearTheMarkWhenAnotherProgramHeldIt()
    {
        using var session = await Backend(FakeAlly.Machine).OpenAsync(Token);
        await DriveAsync(session.FanControllers[0]);
        using (File.OpenRead(markPath))
            await Assert.ThrowsAsync<IOException>(() => session.FanControllers[0].ReleaseAsync(Token));

        await session.FanControllers[0].ReleaseAsync(Token);

        Assert.False(File.Exists(markPath));
    }

    private static async Task DriveAsync(FanController controller)
    {
        await controller.AcquireAsync(Token);
        await Assert.IsType<FirmwareCurveController>(controller).UploadAsync(Ramp, Token);
    }

    private AllyBackend Backend(MachineIdentity machine) =>
        new(new ExperimentalOptions { Experimental = true }, markPath, machine, () => device);
}
