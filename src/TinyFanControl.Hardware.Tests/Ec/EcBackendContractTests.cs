using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Persistence;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class EcBackendContractTests : BackendContractTests, IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeEc device = new();

    public EcBackendContractTests()
    {
        var store = new EcStore(Path.Combine(folder, "ec-profile.json"));
        store.PersistSelection(Validated.OptIn());
        Backend = new EcBackend(
            new ExperimentalOptions(),
            Path.Combine(folder, "ec.driven"),
            store,
            FakeEc.ThinkPad,
            SyntheticAml.Firmware(SyntheticAml.ThinkPad),
            _ => device,
            Validated.Control);
    }

    protected override IHardwareBackend Backend { get; }

    /// <summary>
    /// A register is a read of its own: the fan's speed takes three (high, low, high again), each temperature that reads
    /// one.
    /// </summary>
    protected override int DeviceGroups => 3 + FakeEc.PresentTemperatures.Length;

    protected override int Reads => device.Reads;

    protected override int Writes => device.Writes;

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    protected override bool IsUnderFirmwareControl(string fanId) => device.IsUnderFirmwareControl;

    protected override void LoseEveryReading() => device.IsSilent = true;
}
