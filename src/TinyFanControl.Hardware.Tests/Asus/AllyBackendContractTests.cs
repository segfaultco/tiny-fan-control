using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Asus;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Asus;

public sealed class AllyBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string markPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeAlly device = new();

    public AllyBackendContractTests()
    {
        Backend = new AllyBackend(new ExperimentalOptions { Experimental = true }, markPath, FakeAlly.Machine, () => device);
    }

    protected override IHardwareBackend Backend { get; }

    /// <summary>The two fans and the CPU temperature each take a call.</summary>
    protected override int DeviceGroups => 3;

    protected override int Reads => device.Reads;

    protected override int Writes => device.Writes;

    public void Dispose() => File.Delete(markPath);

    protected override bool IsUnderFirmwareControl(string fanId) =>
        !device.Curves.ContainsKey(fanId == "asus-atk:fan/cpu" ? FakeAlly.CpuFanCurve : FakeAlly.GpuFanCurve);

    protected override void LoseEveryReading()
    {
        device.FanSpeed = null;
        device.CpuTemperature = 0;
    }
}
