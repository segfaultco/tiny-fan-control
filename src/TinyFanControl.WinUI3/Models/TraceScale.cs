using System;
using System.Collections.Generic;

namespace TinyFanControl.WinUI3.Models;

/// <summary>
/// How a 30 s trace fits its lane: each reading as a fraction of the lane's height, from 0 to 1, and null where
/// there was no reading, which the lane leaves blank rather than showing as nothing.
/// </summary>
/// <remarks>
/// A lane is a few cells tall, too few to show a whole range from cold to hot or from standstill to full speed. Each
/// lane is drawn over a band around what its readings did instead, in round steps and never narrower than a set span:
/// a steady reading sits part way up, and a rise climbs the lane. The value beside the lane gives the number.
/// </remarks>
public static class TraceScale
{
    /// <summary>The least a temperature band spans, so a reading that wavers by a degree doesn't fill the lane.</summary>
    public const double MinTemperatureSpanC = 20;

    /// <summary>The least a speed band spans, so a tachometer's jitter doesn't fill the lane.</summary>
    public const double MinSpeedSpanRpm = 400;

    private const double TemperatureStepC = 5;
    private const double SpeedStepRpm = 100;

    /// <summary>
    /// The band temperatures are drawn over: in 5 °C steps, from a step below the coolest reading, at least
    /// <see cref="MinTemperatureSpanC"/> tall and up past the warmest. Null without a reading.
    /// </summary>
    public static (double Low, double High)? TemperatureBand(IReadOnlyList<float?> readings)
    {
        if (Extremes(readings) is not (var coolest, var warmest)) return null;

        var low = Math.Floor((coolest - TemperatureStepC) / TemperatureStepC) * TemperatureStepC;
        var high = Math.Max(low + MinTemperatureSpanC, Math.Ceiling((warmest + 2) / TemperatureStepC) * TemperatureStepC);
        return (low, high);
    }

    /// <summary>
    /// The band speeds are drawn over: from a quarter below the slowest, in 100 RPM steps, at least
    /// <see cref="MinSpeedSpanRpm"/> tall and a quarter past the fastest. A stopped fan's band starts at standstill.
    /// Null without a reading.
    /// </summary>
    public static (double Low, double High)? SpeedBand(IReadOnlyList<float?> rpms)
    {
        if (Extremes(rpms) is not (var slowest, var fastest)) return null;

        var low = Math.Floor(Math.Max(0, slowest) * 0.75 / SpeedStepRpm) * SpeedStepRpm;
        var span = Math.Max(MinSpeedSpanRpm, Math.Ceiling((fastest - low) * 1.25 / SpeedStepRpm) * SpeedStepRpm);
        return (low, low + span);
    }

    public static double?[] Temperatures(IReadOnlyList<float?> readings) => Levels(readings, TemperatureBand(readings));

    public static double?[] Speeds(IReadOnlyList<float?> rpms) => Levels(rpms, SpeedBand(rpms));

    private static double?[] Levels(IReadOnlyList<float?> readings, (double Low, double High)? band)
    {
        var levels = new double?[readings.Count];
        if (band is not (var low, var high)) return levels;

        for (var i = 0; i < levels.Length; i++)
        {
            if (readings[i] is { } value) levels[i] = Math.Clamp((value - low) / (high - low), 0, 1);
        }

        return levels;
    }

    /// <summary>The least and the most of the readings, or null without one.</summary>
    public static (double Least, double Most)? Extremes(IReadOnlyList<float?> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);

        (double Least, double Most)? extremes = null;
        foreach (var reading in readings)
        {
            if (reading is not { } value) continue;

            extremes = extremes is (var least, var most) ? (Math.Min(least, value), Math.Max(most, value)) : (value, value);
        }

        return extremes;
    }
}
