using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FanControl.Hardware.Handhelds;

/// <summary>Which machine this is, as its firmware tells Windows. A value it doesn't tell is empty.</summary>
internal sealed record MachineIdentity(string Manufacturer, string Product, string Board, string BiosVersion)
{
    public static MachineIdentity Current() => OperatingSystem.IsWindows() ? FromRegistry() : new("", "", "", "");

    [SupportedOSPlatform("windows")]
    private static MachineIdentity FromRegistry()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return new(
            ValueOf(bios, "SystemManufacturer"),
            ValueOf(bios, "SystemProductName"),
            ValueOf(bios, "BaseBoardProduct"),
            ValueOf(bios, "BIOSVersion"));
    }

    [SupportedOSPlatform("windows")]
    private static string ValueOf(RegistryKey? key, string name) => (key?.GetValue(name) as string)?.Trim() ?? "";
}
