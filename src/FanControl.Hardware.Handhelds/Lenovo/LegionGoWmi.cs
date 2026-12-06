using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FanControl.Hardware.Handhelds.Lenovo;

/// <summary>A Legion Go's firmware through WMI, which needs no driver.</summary>
[SupportedOSPlatform("windows")]
internal sealed class LegionGoWmi : ILegionGoFirmware
{
    private readonly ManagementObject gameZone;
    private readonly ManagementObject fan;
    private readonly ManagementObject other;

    private LegionGoWmi(ManagementObject gameZone, ManagementObject fan, ManagementObject other)
    {
        this.gameZone = gameZone;
        this.fan = fan;
        this.other = other;
    }

    /// <summary>Gets the firmware, or <see langword="null"/> when Windows doesn't list its WMI classes.</summary>
    public static LegionGoWmi? TryOpen()
    {
        try
        {
            return InstanceOf("LENOVO_GAMEZONE_DATA") is { } gameZone
                && InstanceOf("LENOVO_FAN_METHOD") is { } fan
                && InstanceOf("LENOVO_OTHER_METHOD") is { } other
                    ? new LegionGoWmi(gameZone, fan, other)
                    : null;
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public uint? ReadFeature(uint id) => Read(other, "GetFeatureValue", "value", ("IDs", id));

    public uint? ReadMode() => Read(gameZone, "GetSmartFanMode", "Data");

    public void SelectMode(uint mode)
    {
        using var output = Invoke(gameZone, "SetSmartFanMode", ("Data", mode));
    }

    public uint[] ReadFanTable()
    {
        using var output = Invoke(fan, "Fan_Get_Table", ("FanID", (byte)0), ("SensorID", (byte)0));
        return (uint[])output["FanTable"];
    }

    public void WriteFanTable(byte[] table)
    {
        using var output = Invoke(fan, "Fan_Set_Table", ("FanTable", table));
    }

    public void Dispose()
    {
        gameZone.Dispose();
        fan.Dispose();
        other.Dispose();
    }

    private static ManagementObject? InstanceOf(string className)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {className}");
        using var instances = searcher.Get();
        return instances.Cast<ManagementObject>().FirstOrDefault();
    }

    /// <summary>Reads one number. A reading that fails is missing, so the rest of the tick goes on.</summary>
    private static uint? Read(ManagementObject target, string method, string result, params ReadOnlySpan<(string Name, object Value)> arguments)
    {
        try
        {
            using var output = Invoke(target, method, arguments);
            return Convert.ToUInt32(output[result], CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is ManagementException or COMException)
        {
            return null;
        }
    }

    /// <remarks>WMI has no input to set, and takes none, for a method without arguments.</remarks>
    private static ManagementBaseObject Invoke(ManagementObject target, string method, params ReadOnlySpan<(string Name, object Value)> arguments)
    {
        using var input = arguments.IsEmpty ? null : target.GetMethodParameters(method);
        foreach (var (name, value) in arguments)
        {
            input![name] = value;
        }

        return target.InvokeMethod(method, input, null);
    }
}
