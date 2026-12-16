using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Framework;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Framework;

public sealed class FrameworkBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeFramework device = new(fans: 2);

    public FrameworkBackendContractTests()
    {
        // Untested on a Framework, so only a user who allows it gets it.
        Backend = new FrameworkBackend(new ExperimentalOptions { Experimental = true }, markPath, FakeFramework.Machine, () => device);
    }

    protected override IHardwareBackend Backend { get; }

    /// <summary>One read of the memory map gives every fan and temperature.</summary>
    protected override int DeviceGroups => 1;

    protected override int Reads => device.Reads;

    protected override int Writes => device.Writes;

    public void Dispose() => File.Delete(markPath);

    protected override bool IsUnderFirmwareControl(string fanId) => device.Auto[int.Parse(fanId[(fanId.LastIndexOf('/') + 1)..])];

    protected override void LoseEveryReading()
    {
        foreach (var index in new[] { 0, 1, 2, 4 })
            device.SetTemperatureByte(index, 0xFE);

        device.SetFanSpeed(0, 0xFFFF);
        device.SetFanSpeed(1, 0xFFFF);
    }
}
