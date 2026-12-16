using System.Buffers.Binary;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Lhm;

/// <summary>
/// Whether a GPU is powered off, as a laptop's second one is while nothing uses it. Asks Windows, which knows without
/// asking the GPU: any question to the GPU itself would wake it.
/// </summary>
internal sealed partial class GpuPower
{
    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const uint PresentOfClass = 0x100 | 0x200; // CM_GETIDLIST_FILTER_PRESENT, CM_GETIDLIST_FILTER_CLASS
    private const int PowerStateOffset = 4; // CM_POWER_DATA.PD_MostRecentPowerState
    private const int PowerDeviceD3 = 4;

    private static readonly PropertyKey PowerDataKey = new(new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0), 32); // DEVPKEY_Device_PowerData

    private readonly Dictionary<HardwareType, uint[]> devices;

    private GpuPower(Dictionary<HardwareType, uint[]> devices) => this.devices = devices;

    /// <summary>Finds the GPUs there are now.</summary>
    public static GpuPower Find()
    {
        if (CM_Get_Device_ID_List_Size(out var length, DisplayClass, PresentOfClass) != 0)
            return new([]);

        var ids = new char[length];
        if (CM_Get_Device_ID_List(DisplayClass, ids, length, PresentOfClass) != 0)
            return new([]);

        return new(new string(ids)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(id => (Type: TypeOf(id), Device: CM_Locate_DevNode(out var device, id, 0) == 0 ? device : 0))
            .Where(gpu => gpu.Type is not null)
            .GroupBy(gpu => gpu.Type!.Value, gpu => gpu.Device)
            .ToDictionary(gpus => gpus.Key, gpus => gpus.ToArray()));
    }

    /// <summary>
    /// Whether every GPU of this type is powered off: LibreHardwareMonitor doesn't reliably tell which of them is which, so
    /// one that is on makes its sleeping sibling count as on too. So does one whose state Windows doesn't give.
    /// </summary>
    /// <summary>Whether there is a GPU of this type.</summary>
    public bool Has(HardwareType type) => devices.ContainsKey(type);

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

    private static unsafe bool IsDeviceOff(uint device)
    {
        var key = PowerDataKey;
        Span<byte> powerData = stackalloc byte[64]; // CM_POWER_DATA takes 56
        var size = powerData.Length;
        fixed (byte* buffer = powerData)
        {
            return CM_Get_DevNode_Property(device, in key, out _, buffer, ref size, 0) == 0
                && size >= PowerStateOffset + sizeof(int)
                && BinaryPrimitives.ReadInt32LittleEndian(powerData[PowerStateOffset..]) == PowerDeviceD3;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Category, uint Id);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List_Size(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNode(out uint device, string id, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static unsafe partial int CM_Get_DevNode_Property(uint device, in PropertyKey key, out uint type, byte* buffer, ref int size, uint flags);
}
