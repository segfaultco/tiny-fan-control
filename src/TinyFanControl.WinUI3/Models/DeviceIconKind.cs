using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Models;

/// <summary>Which picture stands for a fan or sensor in lists.</summary>
public enum DeviceIconKind
{
    Fan,
    Cpu,
    Gpu,
    Thermometer,
    Drive,
    Memory,
}

public static class DeviceIcons
{
    /// <summary>A graphics card's own fans show the card; every other fan shows a fan.</summary>
    public static DeviceIconKind ForFan(HardwareKindDto kind) =>
        kind == HardwareKindDto.Gpu ? DeviceIconKind.Gpu : DeviceIconKind.Fan;

    public static DeviceIconKind ForSensor(HardwareKindDto kind) => kind switch
    {
        HardwareKindDto.Cpu => DeviceIconKind.Cpu,
        HardwareKindDto.Gpu => DeviceIconKind.Gpu,
        HardwareKindDto.Storage => DeviceIconKind.Drive,
        HardwareKindDto.Memory => DeviceIconKind.Memory,
        _ => DeviceIconKind.Thermometer,
    };

    /// <summary>Short word for the hardware, used to suggest curve names.</summary>
    public static string Label(HardwareKindDto kind) => kind switch
    {
        HardwareKindDto.Cpu => "CPU",
        HardwareKindDto.Gpu => "GPU",
        HardwareKindDto.Motherboard => Strings.HardwareBoard,
        HardwareKindDto.Cooler => Strings.HardwareCooler,
        HardwareKindDto.Storage => Strings.HardwareDrive,
        HardwareKindDto.Memory => Strings.HardwareMemory,
        _ => Strings.HardwareSystem,
    };
}
