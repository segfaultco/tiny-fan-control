using System;
using System.Collections.Generic;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Models;

public static class CurveMath
{
    public const double MinTemperatureC = 0;
    public const double MaxTemperatureC = 100;
    public const double MaxHysteresisC = SaveFanCurveMessage.MaximumTemperatureHysteresisC;

    /// <summary>Closest two points may get; the service rejects curves with duplicate temperatures.</summary>
    public const double MinimumGapC = 1;

    /// <summary>Fans under <see cref="SlowPercentage"/> at this temperature or more, in °C, are worth a warning.</summary>
    public const double HotTemperatureC = 80;

    /// <inheritdoc cref="HotTemperatureC"/>
    public const double SlowPercentage = 10;

    /// <summary>
    /// What a curve can be off by between two points, whose temperatures the service keeps as floats: exactly 10 % isn't
    /// under it.
    /// </summary>
    private const double Rounding = 0.001;

    /// <summary>
    /// Fan speed for a temperature, evaluated the way the service does: linear between points and flat
    /// before the first and after the last point. <paramref name="points"/> must be sorted by temperature.
    /// </summary>
    public static double Evaluate(IReadOnlyList<CurvePoint> points, double temperatureC)
    {
        if (points.Count == 0) return 0;
        if (temperatureC <= points[0].TemperatureC) return points[0].Percentage;
        if (temperatureC >= points[^1].TemperatureC) return points[^1].Percentage;

        for (var i = 1; i < points.Count; i++)
        {
            var upper = points[i];
            if (temperatureC > upper.TemperatureC) continue;

            var lower = points[i - 1];
            var span = upper.TemperatureC - lower.TemperatureC;
            if (span <= 0) return upper.Percentage;

            var ratio = (temperatureC - lower.TemperatureC) / span;
            return lower.Percentage + ((upper.Percentage - lower.Percentage) * ratio);
        }

        return points[^1].Percentage;
    }

    /// <summary>
    /// Whether the curve gives less than <see cref="SlowPercentage"/> somewhere in the part of the range that is at
    /// <see cref="HotTemperatureC"/> or more.
    /// </summary>
    public static bool IsSlowWhenHot(IReadOnlyList<CurvePoint> points, double fromC = HotTemperatureC, double toC = MaxTemperatureC)
    {
        fromC = Math.Max(fromC, HotTemperatureC);
        if (toC <= fromC) return false;

        // Straight between its points, the curve is lowest at one of them or at an end of the range.
        var lowest = Math.Min(Evaluate(points, fromC), Evaluate(points, toC));
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i].TemperatureC > fromC && points[i].TemperatureC < toC) lowest = Math.Min(lowest, points[i].Percentage);
        }

        return lowest < SlowPercentage - Rounding;
    }

    /// <summary>
    /// The table a firmware-curve fan runs for <paramref name="points"/>, one output per firmware step, resampled the
    /// way the service does: evaluated at each step, rounded, clamped to the firmware's limits, and never falling.
    /// </summary>
    public static int[] Resample(IReadOnlyList<CurvePoint> points, FanControlDto firmware)
    {
        var steps = firmware.FirmwareTemperaturesC;
        var table = new int[steps.Count];
        for (var i = 0; i < table.Length; i++)
        {
            var percent = (int)Math.Round(Evaluate(points, steps[i]), MidpointRounding.AwayFromZero);
            percent = Math.Clamp(percent, firmware.FirmwareMinPercents[i], (int)firmware.MaxPercent);
            table[i] = i == 0 ? percent : Math.Max(percent, table[i - 1]);
        }

        return table;
    }

    /// <summary>
    /// The level a level fan settles on for <paramref name="percentage"/>: the nearest one, switching halfway between
    /// two levels. The service also holds a level within a band around each switch and steps down only after a
    /// while, so the fan doesn't hunt; this ignores both, as a preview of where the curve leads.
    /// </summary>
    public static int LevelFor(IReadOnlyList<FanLevelDto> levels, double percentage)
    {
        var level = 0;
        while (level < levels.Count - 1 && percentage >= (levels[level].Percent + levels[level + 1].Percent) / 2)
            level++;

        return level;
    }
}
