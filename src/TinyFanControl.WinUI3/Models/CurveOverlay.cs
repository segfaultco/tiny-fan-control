using System.Collections.Generic;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Models;

/// <summary>
/// The table a fan that runs its curve in firmware is given, where that differs from the curve as drawn. Points are in
/// chart units: °C and percent.
/// </summary>
/// <param name="Caption">Names the line, for the chart's key.</param>
public sealed record CurveOverlay(
    string Caption,
    IReadOnlyList<(double TemperatureC, double Percentage)> Points)
{
    /// <summary>One point per firmware step: the step's temperature and the output the firmware table gives there.</summary>
    public static CurveOverlay FirmwareTable(CurvePoint[] points, FanControlDto firmware)
    {
        var table = CurveMath.Resample(points, firmware);
        var steps = new List<(double TemperatureC, double Percentage)>(table.Length);
        for (var i = 0; i < table.Length; i++)
        {
            steps.Add((firmware.FirmwareTemperaturesC[i], table[i]));
        }

        return new CurveOverlay(
            $"What the firmware really runs: {Format.Count(table.Length, "stored point")}",
            steps);
    }

    /// <summary>Why the fan doesn't run the curve as drawn, and when the line is there at all.</summary>
    public static (string Reason, string When) ExplainFirmwareTable(string fan, FanControlDto firmware) => (
        $"{fan} runs the curve by itself, in its firmware, which only stores the speed at {firmware.FirmwareTemperaturesC.Count} temperatures. The green dots are what it was given, within the speeds it allows, so it can run a little off the curve you draw.",
        "The line is only there while a fan on this curve runs it in firmware.");
}

/// <summary>The most a boost fan adds over auto, as the chart marks it.</summary>
public sealed record BoostLimit(double Percent, string Label);
