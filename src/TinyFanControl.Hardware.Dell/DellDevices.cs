using System.Buffers.Binary;
using TinyFanControl.Core.Models;

namespace TinyFanControl.Hardware.Dell;

/// <summary>The fans and temperature sensors a Dell laptop says it has. Their commands take an index in these lists.</summary>
internal static class DellDevices
{
    private const uint FanMethod = 0x20;
    private const uint TemperatureMethod = 0x22;

    // A type, then a reading: the speed, or the temperature now, its minimum and maximum, and an unknown byte.
    private const int FanEntrySize = 3;
    private const int TemperatureEntrySize = 5;

    private const int ListHeaderSize = 4;
    private const byte EndOfList = 0xFF;

    public static string[] ReadFanNames(IDellFirmware firmware) =>
        Numbered(Types(firmware.ReadList(FanMethod), FanEntrySize).Select(FanName).ToArray());

    public static (string Name, HardwareKind Kind)[] ReadSensors(IDellFirmware firmware)
    {
        var sensors = Types(firmware.ReadList(TemperatureMethod), TemperatureEntrySize).Select(Sensor).ToArray();
        return Numbered(sensors.Select(sensor => sensor.Name).ToArray()).Zip(sensors, (name, sensor) => (name, sensor.Kind)).ToArray();
    }

    private static IEnumerable<byte> Types(byte[] list, int entrySize)
    {
        // The list starts with its size. The rest of the buffer is zeros, which would read as more CPU fans.
        var end = Math.Min(list.Length, ListHeaderSize + (long)BinaryPrimitives.ReadUInt32LittleEndian(list));
        for (var entry = ListHeaderSize; entry < end && list[entry] != EndOfList; entry += entrySize)
            yield return list[entry];
    }

    private static string FanName(byte type) => type switch
    {
        0x00 => "CPU fan",
        0x02 => "GPU fan",
        _ => "Fan",
    };

    private static (string Name, HardwareKind Kind) Sensor(byte type) => type switch
    {
        0x00 => ("CPU", HardwareKind.Cpu),
        0x11 => ("GPU", HardwareKind.Gpu),
        0x22 or 0x52 => ("Memory", HardwareKind.Memory),
        0x44 => ("Ambient", HardwareKind.Motherboard),
        0x55 => ("Storage", HardwareKind.Storage),
        _ => ("Other", HardwareKind.Other),
    };

    /// <summary>Numbers the names that several devices share: "Ambient 1", "Ambient 2".</summary>
    private static string[] Numbered(string[] names) =>
        names.Select((name, index) => names.Count(other => other == name) == 1 ? name : $"{name} {names.Take(index + 1).Count(other => other == name)}").ToArray();
}
