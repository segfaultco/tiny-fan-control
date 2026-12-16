using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TinyFanControl.Hardware.Platform;

/// <summary>Which machine this is, as its firmware tells Windows. A value it doesn't tell is empty.</summary>
/// <param name="SystemFamily">The product line, e.g. "ThinkPad X1 Carbon Gen 8", where <paramref name="Product"/> is a
/// machine type such as "20U9004HIX".</param>
public sealed record MachineIdentity(string Manufacturer, string Product, string Board, string BiosVersion, string SystemFamily = "")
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
            ValueOf(bios, "BIOSVersion"),
            ValueOf(bios, "SystemFamily"));
    }

    [SupportedOSPlatform("windows")]
    private static string ValueOf(RegistryKey? key, string name) => (key?.GetValue(name) as string)?.Trim() ?? "";
}
