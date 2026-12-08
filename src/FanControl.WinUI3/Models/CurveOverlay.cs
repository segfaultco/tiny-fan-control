using System.Collections.Generic;
using System.Linq;
using FanControl.Ipc;

namespace FanControl.WinUI3.Models;

/// <summary>
/// How a fan follows its curve, where that differs from the curve as drawn. Points are in chart units: °C and percent.
/// </summary>
/// <param name="Caption">Names the line, for the chart's key.</param>
public sealed record CurveOverlay(
    CurveOverlayKind Kind,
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
            CurveOverlayKind.FirmwareTable,
            $"What the firmware really runs: {Format.Count(table.Length, "stored point")}",
            steps);
    }

    /// <summary>Why the fan doesn't run the curve as drawn, and when the line is there at all.</summary>
    public static (string Reason, string When) ExplainFirmwareTable(string fan, FanControlDto firmware) => (
        $"{fan} runs the curve by itself, in its firmware, which only stores the speed at {firmware.FirmwareTemperaturesC.Count} temperatures. The green dots are what it was given, within the speeds it allows, so it can run a little off the curve you draw.",
        "The line is only there while a fan on this curve runs it in firmware.");

    /// <summary>
    /// The staircase a level fan follows across the chart, as a line. The curve is linear between its points, so each
    /// switch is found where the curve crosses it rather than sampled.
    /// </summary>
    public static CurveOverlay LevelStaircase(string fan, CurvePoint[] points, IReadOnlyList<FanLevelDto> levels)
    {
        // The curve bends only at its points, and a level can only change where the curve crosses a switch.
        var cuts = new SortedSet<double> { CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC };
        foreach (var point in points) cuts.Add(point.TemperatureC);

        var breaks = cuts.ToArray();
        for (var i = 1; i < breaks.Length; i++)
        {
            var from = breaks[i - 1];
            var to = breaks[i];
            var fromPercentage = CurveMath.Evaluate(points, from);
            var toPercentage = CurveMath.Evaluate(points, to);
            for (var level = 0; level < levels.Count - 1; level++)
            {
                // The switch point CurveMath.LevelFor uses.
                var switchAt = (levels[level].Percent + levels[level + 1].Percent) / 2;
                if ((fromPercentage - switchAt) * (toPercentage - switchAt) < 0)
                {
                    cuts.Add(from + ((switchAt - fromPercentage) / (toPercentage - fromPercentage) * (to - from)));
                }
            }
        }

        // Each step runs between two cuts, at the level the curve gives in its middle.
        var edges = cuts.ToArray();
        var staircase = new List<(double TemperatureC, double Percentage)>(edges.Length * 2);
        for (var i = 0; i + 1 < edges.Length; i++)
        {
            var percentage = levels[CurveMath.LevelFor(levels, CurveMath.Evaluate(points, (edges[i] + edges[i + 1]) / 2))].Percent;
            staircase.Add((edges[i], percentage));
            staircase.Add((edges[i + 1], percentage));
        }

        return new CurveOverlay(
            CurveOverlayKind.Levels,
            $"What {fan} really does: it only has {Format.Count(levels.Count, "speed")}",
            staircase);
    }

    /// <inheritdoc cref="ExplainFirmwareTable"/>
    /// <param name="now">The reading and the speed the curve gives there, for an example; null without a reading.</param>
    public static (string Reason, string When) ExplainLevels(
        string fan,
        IReadOnlyList<FanLevelDto> levels,
        (double TemperatureC, double Percentage)? now)
    {
        var speeds = string.Join(", ", levels.Select(Describe));
        var example = now is { } reading
            ? $" At {Format.Temperature(reading.TemperatureC)}, for example, you ask for {Format.Percent(reading.Percentage)} and get {Describe(levels[CurveMath.LevelFor(levels, reading.Percentage)])}."
            : "";

        return (
            $"{fan} can't run at just any speed. It has {levels.Count}: {speeds}. The blue curve is what you ask for, and the green line is what this fan does: it takes whichever of its speeds is nearest, so it moves in steps.{example}",
            "The line is only there while a fan on this curve has fixed speeds. Fans that can run at any speed follow the blue curve.");

        static string Describe(FanLevelDto level) => $"{level.Label} ({Format.Percent(level.Percent)})";
    }
}

public enum CurveOverlayKind
{
    /// <summary>The table the firmware is given: one output per temperature step it reads.</summary>
    FirmwareTable,

    /// <summary>A staircase of discrete speeds.</summary>
    Levels,
}

/// <summary>The most a boost fan adds over auto, as the chart marks it.</summary>
public sealed record BoostLimit(double Percent, string Label);
