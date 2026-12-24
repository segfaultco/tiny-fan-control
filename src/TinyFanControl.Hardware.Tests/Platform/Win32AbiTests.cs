using TinyFanControl.Hardware.Dell;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Platform;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Platform;

/// <summary>
/// Read-only smoke tests that exercise CsWin32 and <c>LibraryImport</c> signatures against real Windows system DLLs
/// (<c>advapi32.dll</c>, <c>cfgmgr32.dll</c>, <c>kernel32.dll</c>) without touching any hardware device.
/// </summary>
public sealed class Win32AbiTests
{
    [Fact]
    public void WmiInterface_TryOpen_ReturnsNullForUnknownGuid()
    {
        using var missing = WmiInterface.TryOpen(Guid.NewGuid());
        Assert.Null(missing);
    }

    [Fact]
    public void DeviceDriver_TryOpen_ReturnsNullForMissingDevice()
    {
        using var missing = DeviceDriver.TryOpen(@"\\.\TinyFanControl_NonExistent_Device");
        Assert.Null(missing);
    }

    [Fact]
    public void GpuPower_Find_QueriesDisplayClassWithoutThrowing()
    {
        var power = GpuPower.Find();
        Assert.NotNull(power);
        _ = power.IsOff(LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia);
        _ = power.IsOff(LibreHardwareMonitor.Hardware.HardwareType.GpuAmd);
    }

    [Fact]
    public void AcpiTables_Read_ReturnsNullForUnknownSignature()
    {
        Assert.Null(AcpiTables.Read("ZZZZ"));
    }
}
