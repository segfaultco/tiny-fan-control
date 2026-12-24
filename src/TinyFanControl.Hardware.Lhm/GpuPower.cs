using LibreHardwareMonitor.Hardware;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.System.Power;

namespace TinyFanControl.Hardware.Lhm;

/// <summary>
/// Whether a GPU is powered off, as a laptop's second one is while nothing uses it. Asks Windows, which knows without
/// asking the GPU: any question to the GPU itself would wake it.
/// </summary>
internal sealed class GpuPower
{
    private const uint PresentOfClass = PInvoke.CM_GETIDLIST_FILTER_PRESENT | PInvoke.CM_GETIDLIST_FILTER_CLASS;

    private readonly Dictionary<HardwareType, uint[]> devices;

    private GpuPower(Dictionary<HardwareType, uint[]> devices) => this.devices = devices;

    /// <summary>Finds the GPUs there are now.</summary>
    public static unsafe GpuPower Find()
    {
        var displayClass = PInvoke.GUID_DEVCLASS_DISPLAY.ToString("B");
        if (PInvoke.CM_Get_Device_ID_List_Size(out var length, displayClass, PresentOfClass) != CONFIGRET.CR_SUCCESS || length == 0)
            return new([]);

        var ids = new char[length];
        fixed (char* idsPtr = ids)
        {
            if (PInvoke.CM_Get_Device_ID_List(displayClass, idsPtr, length, PresentOfClass) != CONFIGRET.CR_SUCCESS)
                return new([]);
        }

        return new(new string(ids)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(id => (Type: TypeOf(id), Device: LocateDevNode(id)))
            .Where(gpu => gpu.Type is not null)
            .GroupBy(gpu => gpu.Type!.Value, gpu => gpu.Device)
            .ToDictionary(gpus => gpus.Key, gpus => gpus.ToArray()));
    }

    /// <summary>Whether there is a GPU of this type.</summary>
    public bool Has(HardwareType type) => devices.ContainsKey(type);

    /// <summary>
    /// Whether every GPU of this type is powered off: LibreHardwareMonitor doesn't reliably tell which of them is which, so
    /// one that is on makes its sleeping sibling count as on too. So does one whose state Windows doesn't give.
    /// </summary>
    public bool IsOff(HardwareType type)
    {
        if (!devices.TryGetValue(type, out var gpus) || gpus.Length == 0)
            return false;

        for (var i = 0; i < gpus.Length; i++)
        {
            if (!IsDeviceOff(gpus[i]))
                return false;
        }

        return true;
    }

    private static HardwareType? TypeOf(string id) =>
        id.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase) ? HardwareType.GpuNvidia
        : id.StartsWith(@"PCI\VEN_1002&", StringComparison.OrdinalIgnoreCase) ? HardwareType.GpuAmd
        : id.StartsWith(@"PCI\VEN_8086&", StringComparison.OrdinalIgnoreCase) ? HardwareType.GpuIntel
        : null;

    private static unsafe uint LocateDevNode(string id)
    {
        fixed (char* idPtr = id)
        {
            return PInvoke.CM_Locate_DevNode(out var device, idPtr, CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL) == CONFIGRET.CR_SUCCESS
                ? device
                : 0;
        }
    }

    private static unsafe bool IsDeviceOff(uint device)
    {
        CM_POWER_DATA powerData = default;
        var key = PInvoke.DEVPKEY_Device_PowerData;
        var size = (uint)sizeof(CM_POWER_DATA);
        return PInvoke.CM_Get_DevNode_Property(device, in key, out _, new Span<byte>(&powerData, sizeof(CM_POWER_DATA)), ref size, 0) == CONFIGRET.CR_SUCCESS
            && size >= (uint)sizeof(CM_POWER_DATA)
            && powerData.PD_MostRecentPowerState == DEVICE_POWER_STATE.PowerDeviceD3;
    }
}
