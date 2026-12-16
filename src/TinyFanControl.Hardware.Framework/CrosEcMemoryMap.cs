using System.Buffers.Binary;
using System.Text;

namespace TinyFanControl.Hardware.Framework;

/// <summary>
/// Where a ChromeOS EC keeps its fans' speeds and temperatures, and how they read; from Chromium EC's
/// <c>include/ec_commands.h</c> (BSD-style license).
/// </summary>
internal static class CrosEcMemoryMap
{
    /// <summary>Temperatures 0 to 15, a byte each.</summary>
    public const int Temperatures = 0x00;
    public const int TemperatureCount = 16;

    /// <summary>Fans 0 to 3, a little-endian 16-bit RPM each.</summary>
    public const int Fans = 0x10;
    public const int FanCount = 4;

    /// <summary>Temperatures 16 to 23, only from thermal version 2.</summary>
    public const int MoreTemperatures = 0x18;
    public const int MoreTemperatureCount = 8;

    /// <summary>"EC", when the map is there.</summary>
    public const int Id = 0x20;

    /// <summary>The version of the layout of everything before <see cref="Id"/>.</summary>
    public const int ThermalVersion = 0x23;

    /// <summary>Everything up to and including <see cref="ThermalVersion"/>: one read gives every reading and the version.</summary>
    public const int ReadingsSize = ThermalVersion + 1;

    /// <summary>A temperature is stored in kelvin, less this.</summary>
    private const int TemperatureOffset = 200;

    /// <summary>From here up, a temperature byte isn't a reading: not calibrated, not powered, an error, not present.</summary>
    private const byte FirstTemperatureStatus = 0xFC;

    private const byte TemperatureNotPresent = 0xFF;

    private const ushort FanNotPresent = 0xFFFF;

    /// <summary>What older controllers report for a fan that stopped although it was driven.</summary>
    private const ushort FanStalled = 0xFFFE;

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
    public const ushort GetCommandVersions = 0x0008;

    /// <summary>v0: a duty in percent for every fan. v1: a duty and a fan's index.</summary>
    public const ushort SetFanDuty = 0x0024;

    /// <summary>v0: every fan back under the controller's own thermal control. v1: one fan, by index.</summary>
    public const ushort AutomaticFanControl = 0x0052;

    /// <summary>A sensor's name, 32 bytes, and its type.</summary>
    public const ushort TemperatureSensorInfo = 0x0070;

    public static byte[] Duty(int percent) => LittleEndian((uint)percent);

    /// <summary>
    /// The duty and the fan's index, 32 bits each, as framework_tool sends them. The header declares the index a byte;
    /// the controller reads it first, so the rest is padding.
    /// </summary>
    public static byte[] Duty(int percent, int fan) => [.. LittleEndian((uint)percent), .. LittleEndian((uint)fan)];

    /// <summary>The command versions a controller takes, a bit each, or only version 0 when it can't tell.</summary>
    public static uint VersionsOf(ICrosEc controller, ushort command) =>
        controller.Run(GetCommandVersions, 0, [(byte)command]) is { Length: >= 4 } mask ? BinaryPrimitives.ReadUInt32LittleEndian(mask) : 1;

    /// <summary>A sensor's name and type, or <see langword="null"/> when the controller doesn't say.</summary>
    public static (string Name, byte Type)? SensorInfo(ICrosEc controller, int index)
    {
        if (controller.Run(TemperatureSensorInfo, 0, [(byte)index]) is not { Length: >= 33 } info)
            return null;

        var field = info.AsSpan(0, 32);
        var end = field.IndexOf((byte)0);
        var name = Encoding.ASCII.GetString(end < 0 ? field : field[..end]).Trim();
        return name.Length == 0 ? null : (name, info[32]);
    }

    private static byte[] LittleEndian(uint value)
    {
        var bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }
}
