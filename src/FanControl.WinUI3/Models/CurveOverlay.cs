using System.Collections.Generic;
using System.Linq;
using FanControl.Ipc;

namespace FanControl.WinUI3.Models;

/// <summary>
/// How a fan follows its curve, where that differs from the curve as drawn. Points are in chart units: °C and percent.
/// </summary>
public sealed record CurveOverlay(CurveOverlayKind Kind, string Caption, IReadOnlyList<(double TemperatureC, double Percentage)> Points)
{
    /// <summary>One point per firmware step: the step's temperature and the output the firmware table gives there.</summary>
    public static CurveOverlay FirmwareTable(string caption, CurvePoint[] points, FanControlDto firmware)
    {
        var table = CurveMath.Resample(points, firmware);
        var steps = new List<(double TemperatureC, double Percentage)>(table.Length);
        for (var i = 0; i < table.Length; i++)
        {
            steps.Add((firmware.FirmwareTemperaturesC[i], table[i]));
        }

        return new CurveOverlay(CurveOverlayKind.FirmwareTable, caption, steps);
    }

    /// <summary>
    /// The staircase a level fan follows across the chart, as a line. The curve is linear between its points, so each
    /// switch is found where the curve crosses it rather than sampled.
    /// </summary>
    public static CurveOverlay LevelStaircase(string caption, CurvePoint[] points, IReadOnlyList<FanLevelDto> levels)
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

        return new CurveOverlay(CurveOverlayKind.Levels, caption, staircase);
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
