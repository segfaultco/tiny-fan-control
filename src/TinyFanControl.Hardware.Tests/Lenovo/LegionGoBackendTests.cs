using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lenovo;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lenovo;

public sealed class LegionGoBackendTests : IDisposable
{
    private static readonly FirmwareCurveTable FullSpeed = new(Enumerable.Repeat(100, 10));

    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeLegionGo device = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => File.Delete(markPath);

    [Theory]
    [InlineData("LENOVO", "83E1", ProbeResult.Supported)]
    [InlineData("LENOVO", "83L3", ProbeResult.Supported)]
    [InlineData("LENOVO", "83N0", ProbeResult.Unsupported)]
    [InlineData("LENOVO", "82JW", ProbeResult.Unsupported)]
    [InlineData("ASUSTeK COMPUTER INC.", "83E1", ProbeResult.Unsupported)]
    [InlineData("", "", ProbeResult.Unsupported)]
    public void Probe_KnowsTheLegionGoAndGoS(string manufacturer, string product, ProbeResult expected)
    {
        var backend = Backend(FakeLegionGo.Machine with { Manufacturer = manufacturer, Product = product });

        Assert.Equal(expected, backend.Probe().Result);
    }

    [Fact]
    public void Probe_StaysExperimentalUntilTheUserAllowsIt()
    {
        var backend = new LegionGoBackend(new ExperimentalOptions(), markPath, FakeLegionGo.Machine, () => throw new InvalidOperationException("Opened."));

        var probe = backend.Probe();

        Assert.Equal(ProbeResult.Experimental, probe.Result);
        Assert.Contains("TinyFanControl:Backends:lenovo-wmi:Experimental", probe.Reason);
    }

    [Fact]
    public void Probe_IsUnsupportedWithoutTheFirmwareInterface()
    {
        var backend = new LegionGoBackend(new ExperimentalOptions { Experimental = true }, markPath, FakeLegionGo.Machine, () => null);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
    }

    [Theory]
    [InlineData("83E1", "N3CN28WW", false)]
    [InlineData("83E1", "N3CN29WW", true)]
    [InlineData("83E1", "unknown", false)]
    [InlineData("83L3", "QCCN39WW", false)]
    public async Task OpenAsync_OffersTheCurveOnlyWhereItCanBeHandedBack(string product, string bios, bool expected)
    {
        using var session = await Backend(FakeLegionGo.Machine with { Product = product, BiosVersion = bios }).OpenAsync(Token);

        Assert.Equal(expected, Assert.Single(session.Fans).IsControllable);
        Assert.Equal(expected, Assert.Single(session.ThermalProfiles).Contains("lenovo-wmi:profile/custom"));
    }

    [Fact]
    public void Encode_LaysTheTableOutAsTheFirmwareTakesIt()
    {
        var encoded = LegionGoFanTable.Encode(new FirmwareCurveTable([44, 48, 55, 60, 71, 79, 87, 87, 100, 100]));

        Assert.Equal(
            "0000" + "0A000000" + "2C0030003700" + "3C0047004F00" + "570057006400" + "6400"
            + "00" + "0A000000" + "0A0014001E00" + "28003200" + "3C0046005000" + "5A006400" + "00",
            Convert.ToHexString(encoded.AsSpan(0, 0x34)));
        Assert.Equal(64, encoded.Length);
        Assert.All(encoded.Skip(0x34), value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task Upload_TakesACurveThatIsQuietUntilTheDeviceIsHot()
    {
        using var session = await Backend(FakeLegionGo.Machine).OpenAsync(Token);
        var controller = Assert.IsType<FirmwareCurveController>(Assert.Single(session.FanControllers));
        await controller.AcquireAsync(Token);

        await controller.UploadAsync(new FirmwareCurveTable([20, 20, 20, 20, 28, 35, 53, 80, 100, 100]), Token);

        Assert.True(device.RunsTable);
    }

    [Fact]
    public async Task Upload_RefusesACurveThatIsQuietWhenTheDeviceIsHot()
    {
        using var session = await Backend(FakeLegionGo.Machine).OpenAsync(Token);
        var controller = Assert.IsType<FirmwareCurveController>(Assert.Single(session.FanControllers));
        await controller.AcquireAsync(Token);

        await Assert.ThrowsAsync<ArgumentException>(
            () => controller.UploadAsync(new FirmwareCurveTable([20, 20, 20, 20, 28, 35, 53, 53, 53, 53]), Token));

        Assert.False(device.RunsTable);
    }

    [Theory]
    [InlineData(1u, new uint[] { 1 })]
    [InlineData(3u, new uint[] { 3 })]
    [InlineData(0xFFu, new uint[] { 3, 0xFF })]
    [InlineData(0xE0u, new uint[] { 2 })]
    public async Task Release_SelectsTheModeItIsIn(uint mode, uint[] selected)
    {
        using var session = await Backend(FakeLegionGo.Machine).OpenAsync(Token);
        var controller = Assert.IsType<FirmwareCurveController>(Assert.Single(session.FanControllers));
        await controller.AcquireAsync(Token);
        await controller.UploadAsync(FullSpeed, Token);
        Assert.True(device.RunsTable);

        device.Mode = mode;
        await controller.ReleaseAsync(Token);

        Assert.False(device.RunsTable);
        Assert.Equal(selected, device.SelectedModes);
    }

    [Fact]
    public async Task Acquiring_LeavesTheModeAlone()
    {
        using var session = await Backend(FakeLegionGo.Machine).OpenAsync(Token);
        var controller = Assert.IsType<FirmwareCurveController>(Assert.Single(session.FanControllers));

        await controller.AcquireAsync(Token);
        await controller.UploadAsync(FullSpeed, Token);

        Assert.Empty(device.SelectedModes);
    }

    private LegionGoBackend Backend(MachineIdentity machine) =>
        new(new ExperimentalOptions { Experimental = true }, markPath, machine, () => device);
}
