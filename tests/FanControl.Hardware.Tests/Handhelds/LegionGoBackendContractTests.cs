using FanControl.Core.Hardware;
using FanControl.Hardware.Handhelds;
using FanControl.Hardware.Handhelds.Lenovo;

namespace FanControl.Hardware.Tests.Handhelds;

public sealed class LegionGoBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string markPath = Path.GetTempFileName();
    private readonly FakeLegionGo device = new();

    public LegionGoBackendContractTests()
    {
        // The mark is the file's existence; only its unique name is wanted.
        File.Delete(markPath);
        Backend = new LegionGoBackend(new HandheldOptions { Experimental = true }, markPath, FakeLegionGo.Machine, () => device);
    }

    protected override IHardwareBackend Backend { get; }

    /// <summary>The fan, the CPU temperature and the thermal mode each take a call.</summary>
    protected override int DeviceGroups => 3;

    protected override int Reads => device.Reads;

    protected override int Writes => device.Writes;

    public void Dispose() => File.Delete(markPath);

    protected override bool IsUnderFirmwareControl(string fanId) => !device.RunsTable;

    protected override void LoseEveryReading()
    {
        device.FanRpm = null;
        device.CpuTemperature = 0;
    }
}
