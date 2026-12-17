using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TinyFanControl.Hardware.Lenovo;

/// <summary>A Legion Go's firmware through WMI, which needs no driver.</summary>
[SupportedOSPlatform("windows")]
internal sealed class LegionGoWmi : ILegionGoFirmware
{
    private readonly WmiConnection connection;
    private readonly WmiObject gameZone;
    private readonly WmiObject fan;
    private readonly WmiObject other;
    private WmiParameters? featureInput;

    private LegionGoWmi(WmiConnection connection, WmiObject gameZone, WmiObject fan, WmiObject other)
    {
        this.connection = connection;
        this.gameZone = gameZone;
        this.fan = fan;
        this.other = other;
    }

    /// <summary>Gets the firmware, or <see langword="null"/> when Windows doesn't list its WMI classes.</summary>
    public static LegionGoWmi? TryOpen()
    {
        var connection = WmiConnection.TryConnect(@"root\WMI");
        var gameZone = connection?.TryFindFirst("LENOVO_GAMEZONE_DATA");
        var fan = gameZone is null ? null : connection!.TryFindFirst("LENOVO_FAN_METHOD");
        var other = fan is null ? null : connection!.TryFindFirst("LENOVO_OTHER_METHOD");
        if (other is not null)
            return new LegionGoWmi(connection!, gameZone!, fan!, other);

        // Nothing was read from the instances yet, so only the connection holds anything.
        connection?.Dispose();
        return null;
    }

    public uint? ReadFeature(uint id)
    {
        try
        {
            var input = featureInput ??= other.CreateMethodParameters("GetFeatureValue");
            input.SetUInt32("IDs", id);
            using var output = other.Invoke("GetFeatureValue", input);
            return output?.GetUInt32("value");
        }
        catch (COMException)
        {
            return null;
        }
    }

    public uint? ReadMode()
    {
        try
        {
            using var output = gameZone.Invoke("GetSmartFanMode", input: null);
            return output?.GetUInt32("Data");
        }
        catch (COMException)
        {
            return null;
        }
    }

    public void SelectMode(uint mode)
    {
        using var input = gameZone.CreateMethodParameters("SetSmartFanMode");
        input.SetUInt32("Data", mode);
        using var output = gameZone.Invoke("SetSmartFanMode", input);
    }

    public uint[] ReadFanTable()
    {
        using var input = fan.CreateMethodParameters("Fan_Get_Table");
        input.SetByte("FanID", 0);
        input.SetByte("SensorID", 0);
        using var output = fan.Invoke("Fan_Get_Table", input)
            ?? throw new COMException("LENOVO_FAN_METHOD.Fan_Get_Table returned no output.");
        return output.GetUInt32Array("FanTable");
    }

    public void WriteFanTable(byte[] table)
    {
        using var input = fan.CreateMethodParameters("Fan_Set_Table");
        input.SetByteArray("FanTable", table);
        using var output = fan.Invoke("Fan_Set_Table", input);
    }

    public void Dispose()
    {
        featureInput?.Dispose();
        featureInput = null;
        other.Dispose();
        fan.Dispose();
        gameZone.Dispose();
        connection.Dispose();
    }
}
