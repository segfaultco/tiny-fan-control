using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using TinyFanControl.Hardware.Framework.Native;

namespace TinyFanControl.Hardware.Framework;

/// <summary>
/// Where a ChromeOS EC keeps its fans' speeds and temperatures, and how they read; from Chromium EC's
/// <c>include/ec_commands.h</c> (BSD-style license), generated in <see cref="CrosEcNative"/>.
/// </summary>
internal static class CrosEcMemoryMap
{
    /// <summary>Temperatures 0 to 15, a byte each.</summary>
    public const int Temperatures = CrosEcNative.EC_MEMMAP_TEMP_SENSOR;
    public const int TemperatureCount = CrosEcNative.EC_TEMP_SENSOR_ENTRIES;

    /// <summary>Fans 0 to 3, a little-endian 16-bit RPM each.</summary>
    public const int Fans = CrosEcNative.EC_MEMMAP_FAN;
    public const int FanCount = CrosEcNative.EC_FAN_SPEED_ENTRIES;

    /// <summary>Temperatures 16 to 23, only from thermal version 2.</summary>
    public const int MoreTemperatures = CrosEcNative.EC_MEMMAP_TEMP_SENSOR_B;
    public const int MoreTemperatureCount = CrosEcNative.EC_TEMP_SENSOR_B_ENTRIES;

    /// <summary>"EC", when the map is there.</summary>
    public const int Id = CrosEcNative.EC_MEMMAP_ID;

    /// <summary>The version of the layout of everything before <see cref="Id"/>.</summary>
    public const int ThermalVersion = CrosEcNative.EC_MEMMAP_THERMAL_VERSION;

    /// <summary>Everything up to and including <see cref="ThermalVersion"/>: one read gives every reading and the version.</summary>
    public const int ReadingsSize = ThermalVersion + 1;

    /// <summary>A temperature is stored in kelvin, less this.</summary>
    private const int TemperatureOffset = CrosEcNative.EC_TEMP_SENSOR_OFFSET;

    /// <summary>From here up, a temperature byte isn't a reading: not calibrated, not powered, an error, not present.</summary>
    private const byte FirstTemperatureStatus = CrosEcNative.EC_TEMP_SENSOR_NOT_CALIBRATED;

    private const byte TemperatureNotPresent = CrosEcNative.EC_TEMP_SENSOR_NOT_PRESENT;

    private const ushort FanNotPresent = CrosEcNative.EC_FAN_SPEED_NOT_PRESENT;

    /// <summary>What older controllers report for a fan that stopped although it was driven.</summary>
    private const ushort FanStalled = CrosEcNative.EC_FAN_SPEED_STALLED_DEPRECATED;

    public static bool HasSignature(ReadOnlySpan<byte> id) => id is [(byte)'E', (byte)'C', ..];

    /// <summary>The indexes of the temperatures this controller has.</summary>
    public static int[] PresentTemperatures(ReadOnlySpan<byte> map)
    {
        var present = new List<int>();
        var count = TemperatureCount + (map[ThermalVersion] >= 2 ? MoreTemperatureCount : 0);
        for (var index = 0; index < count; index++)
        {
            if (map[TemperatureOffsetOf(index)] != TemperatureNotPresent)
                present.Add(index);
        }

        return present.ToArray();
    }

    /// <summary>The indexes of the fans this controller has.</summary>
    public static int[] PresentFans(ReadOnlySpan<byte> map)
    {
        var present = new List<int>();
        for (var index = 0; index < FanCount; index++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(map[(Fans + (2 * index))..]) != FanNotPresent)
                present.Add(index);
        }

        return present.ToArray();
    }

    /// <summary>A temperature in °C, or <see langword="null"/> when the sensor gives none now.</summary>
    public static float? Temperature(ReadOnlySpan<byte> map, int index) =>
        map[TemperatureOffsetOf(index)] is < FirstTemperatureStatus and var stored ? stored + TemperatureOffset - 273.15f : null;

    /// <summary>A fan's speed in RPM, or <see langword="null"/> when the fan isn't there.</summary>
    public static float? FanSpeed(ReadOnlySpan<byte> map, int index) =>
        BinaryPrimitives.ReadUInt16LittleEndian(map[(Fans + (2 * index))..]) switch
        {
            FanNotPresent => null,
            FanStalled => 0,
            var rpm => rpm,
        };

    private static int TemperatureOffsetOf(int index) =>
        index < TemperatureCount ? Temperatures + index : MoreTemperatures + index - TemperatureCount;
}

/// <summary>The host commands the backend sends, from Chromium EC's <c>include/ec_commands.h</c>.</summary>
internal static class CrosEcCommands
{
    /// <summary>Which versions of a command the controller takes: a command number in, a bit per version out.</summary>
    public const ushort GetCommandVersions = CrosEcNative.EC_CMD_GET_CMD_VERSIONS;

    /// <summary>v0: a duty in percent for every fan. v1: a duty and a fan's index.</summary>
    public const ushort SetFanDuty = CrosEcNative.EC_CMD_PWM_SET_FAN_DUTY;

    /// <summary>v0: every fan back under the controller's own thermal control. v1: one fan, by index.</summary>
    public const ushort AutomaticFanControl = CrosEcNative.EC_CMD_THERMAL_AUTO_FAN_CTRL;

    /// <summary>A sensor's name, 32 bytes, and its type.</summary>
    public const ushort TemperatureSensorInfo = CrosEcNative.EC_CMD_TEMP_SENSOR_GET_INFO;

    public static byte[] Duty(int percent) => LittleEndian((uint)percent);

    /// <summary>
    /// The duty and the fan's index, 32 bits each, as framework_tool sends them. The header declares the index a byte;
    /// the controller reads it first, so the rest is padding.
    /// </summary>
    public static byte[] Duty(int percent, int fan) => [.. LittleEndian((uint)percent), .. LittleEndian((uint)fan)];

    /// <summary>The command versions a controller takes, a bit each, or only version 0 when it can't tell.</summary>
    public static uint VersionsOf(ICrosEc controller, ushort command) =>
        MemoryMarshal.TryRead(controller.Run(GetCommandVersions, 0, [(byte)command]), out ec_response_get_cmd_versions response) ? response.version_mask : 1;

    /// <summary>A sensor's name and type, or <see langword="null"/> when the controller doesn't say.</summary>
    public static (string Name, byte Type)? SensorInfo(ICrosEc controller, int index)
    {
        if (!MemoryMarshal.TryRead(controller.Run(TemperatureSensorInfo, 0, [(byte)index]), out ec_response_temp_sensor_get_info info))
            return null;

        var field = MemoryMarshal.AsBytes<sbyte>(info.sensor_name);
        var end = field.IndexOf((byte)0);
        var name = Encoding.ASCII.GetString(end < 0 ? field : field[..end]).Trim();
        return name.Length == 0 ? null : (name, info.sensor_type);
    }

    private static byte[] LittleEndian(uint value)
    {
        var bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }
}
