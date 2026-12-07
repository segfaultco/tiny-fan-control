using FanControl.Core.Hardware;
using FanControl.Hardware.Dell;
using FanControl.Hardware.Platform;

namespace FanControl.Hardware.Tests.Dell;

public sealed class DellBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string markPath = Path.GetTempFileName();
    private readonly FakeDell device = new();

    public DellBackendContractTests()
    {
        // The mark is the file's existence; only its unique name is wanted.
        File.Delete(markPath);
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
