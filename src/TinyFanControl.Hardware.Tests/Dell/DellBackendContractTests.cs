using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Dell;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Dell;

public sealed class DellBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeDell device = new();

    public DellBackendContractTests()
    {
        Backend = new DellBackend(new ExperimentalOptions(), markPath, FakeDell.Machine, () => device);
    }

    protected override IHardwareBackend Backend { get; }

    /// <summary>The 2 fans, the 11 temperatures and the thermal mode each take a call.</summary>
    protected override int DeviceGroups => 14;

    protected override int Reads => device.Reads;

    protected override int Writes => device.Writes;

    public void Dispose() => File.Delete(markPath);

    protected override bool IsUnderFirmwareControl(string fanId) => device.FirmwareRunsFans;

    protected override void LoseEveryReading()
    {
        device.FanSpeed = null;
        device.Temperature = null;
    }
}
