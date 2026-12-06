using System.Buffers.Binary;
using FanControl.Core.Models;

namespace FanControl.Hardware.Handhelds.Lenovo;

/// <summary>The fan table of a Legion Go: ten speeds, in percent, at fixed temperatures.</summary>
internal static class LegionGoFanTable
{
    private const int EncodedSize = 64;
    private const int SpeedCountOffset = 0x02;
    private const int SpeedsOffset = 0x06;
    private const int TemperatureCountOffset = 0x1B;
    private const int TemperaturesOffset = 0x1F;

    /// <remarks>
    /// The minimums are those of Lenovo's own app. The firmware takes less, but a fan that slow can overheat the device.
    /// </remarks>
    public static FirmwareCurveShape Shape { get; } = new([10, 20, 30, 40, 50, 60, 70, 80, 90, 100])
    {
        MinPercents = [44, 48, 55, 60, 71, 79, 87, 87, 100, 100],
    };

    /// <summary>
    /// Lays <paramref name="table"/> out as the firmware takes it: the number of speeds, the speeds, the number of
    /// temperatures, the temperatures, all little-endian. The firmware ignores the other bytes.
    /// </summary>
    public static byte[] Encode(FirmwareCurveTable table)
    {
        var encoded = new byte[EncodedSize];
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(SpeedCountOffset), table.Percentages.Count);
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(TemperatureCountOffset), Shape.TemperaturesC.Count);
        for (var step = 0; step < table.Percentages.Count; step++)
        {
            var offset = step * sizeof(ushort);
            BinaryPrimitives.WriteUInt16LittleEndian(encoded.AsSpan(SpeedsOffset + offset), (ushort)table.Percentages[step]);
            BinaryPrimitives.WriteUInt16LittleEndian(encoded.AsSpan(TemperaturesOffset + offset), (ushort)Shape.TemperaturesC[step]);
        }

        return encoded;
    }
}
