using FanControl.Core.Models;

namespace FanControl.Hardware.Handhelds.Asus;

/// <summary>The fan curve of a ROG Ally: eight points, each a temperature and a speed in percent.</summary>
internal static class AllyFanCurve
{
    /// <remarks>
    /// The minimums are this app's own choice, so that a curve left low can't overheat the device. Some BIOS versions
    /// are said to misbehave at 100 %, so curves stop at 99.
    /// </remarks>
    public static FirmwareCurveShape Shape { get; } = new([30, 40, 50, 60, 70, 80, 90, 100], maxPercent: 99)
    {
        MinPercents = [0, 0, 0, 0, 20, 40, 60, 80],
    };

    /// <summary>Lays <paramref name="table"/> out as the firmware takes it: the temperatures, then the speeds, a byte each.</summary>
    public static byte[] Encode(FirmwareCurveTable table) =>
    [
        .. Shape.TemperaturesC.Select(temperature => (byte)temperature),
        .. table.Percentages.Select(percent => (byte)percent),
    ];
}
