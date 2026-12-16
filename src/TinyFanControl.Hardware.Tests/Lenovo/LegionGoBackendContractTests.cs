using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Lenovo;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Lenovo;

public sealed class LegionGoBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeLegionGo device = new();

    public LegionGoBackendContractTests()
    {
        Backend = new LegionGoBackend(new ExperimentalOptions { Experimental = true }, markPath, FakeLegionGo.Machine, () => device);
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
