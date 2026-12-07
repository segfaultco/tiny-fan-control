using System.Runtime.InteropServices;

namespace FanControl.Hardware.Lhm;

/// <summary>
/// Whether the NVIDIA GPU is powered off, as a laptop's is while nothing uses it. Asks Windows, which knows without
/// asking the GPU: any question to the GPU itself would wake it.
/// </summary>
internal sealed class NvidiaPower
{
    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string NvidiaPrefix = @"PCI\VEN_10DE&";
    private const uint PresentOfClass = 0x100 | 0x200; // CM_GETIDLIST_FILTER_PRESENT, CM_GETIDLIST_FILTER_CLASS
    private const int PowerStateOffset = 4; // CM_POWER_DATA.PD_MostRecentPowerState
    private const int PowerDeviceD3 = 4;

    private readonly uint[] devices;
    private readonly byte[] powerData = new byte[64]; // CM_POWER_DATA takes 56

    private NvidiaPower(uint[] devices) => this.devices = devices;

    /// <summary>Finds the NVIDIA GPUs there are now.</summary>
    public static NvidiaPower Find()
    {
        if (CM_Get_Device_ID_List_Size(out var length, DisplayClass, PresentOfClass) != 0)
            return new([]);

        var ids = new char[length];
        if (CM_Get_Device_ID_List(DisplayClass, ids, length, PresentOfClass) != 0)
            return new([]);

        return new([.. new string(ids)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(id => id.StartsWith(NvidiaPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(id => CM_Locate_DevNode(out var device, id, 0) == 0 ? device : 0)]);
    }

    /// <summary>
    /// Gets whether every NVIDIA GPU is powered off. LibreHardwareMonitor doesn't tell which of them is which. One whose
    /// state Windows doesn't give counts as on.
    /// </summary>
    public bool IsOff => devices.Length > 0 && Array.TrueForAll(devices, IsDeviceOff);

    private bool IsDeviceOff(uint device)
    {
        var key = new PropertyKey(new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0), 32); // DEVPKEY_Device_PowerData
        var size = powerData.Length;
        return CM_Get_DevNode_Property(device, in key, out _, powerData, ref size, 0) == 0
            && size >= PowerStateOffset + sizeof(int)
            && BitConverter.ToInt32(powerData, PowerStateOffset) == PowerDeviceD3;
    }

    private readonly record struct PropertyKey(Guid Category, uint Id);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List_Size(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNode(out uint device, string id, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW", ExactSpelling = true)]
    private static extern int CM_Get_DevNode_Property(uint device, in PropertyKey key, out uint type, [Out] byte[] buffer, ref int size, uint flags);
}
