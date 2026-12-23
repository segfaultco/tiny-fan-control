using System;
using System.Collections.Generic;

namespace TinyFanControl.WinUI3.Models;

/// <param name="Description">One line for pickers: what the preset trades off.</param>
public sealed record CurvePreset(string Name, string Description, IReadOnlyList<CurvePoint> Points);

public static class CurvePresets
{
    /// <summary>Shown in place of a preset name once the points no longer match any preset.</summary>
    public static string CustomName => Strings.PresetCustom;

    // Explicit array casts: CsWinRT has no trim/AOT-safe concrete type for a collection expression that
    // targets IReadOnlyList<T> (CsWinRT1032).
    public static IReadOnlyList<CurvePreset> All { get; } =
    (CurvePreset[])[
        new(Strings.PresetSilent, Strings.PresetSilentHint, (CurvePoint[])[new(40, 20), new(60, 35), new(75, 60), new(85, 100)]),
        new(Strings.PresetBalanced, Strings.PresetBalancedHint, (CurvePoint[])[new(30, 25), new(50, 40), new(65, 65), new(80, 100)]),
        new(Strings.PresetPerformance, Strings.PresetPerformanceHint, (CurvePoint[])[new(30, 40), new(45, 55), new(60, 80), new(70, 100)]),
        new(Strings.PresetFullSpeed, Strings.PresetFullSpeedHint, (CurvePoint[])[new(0, 100)]),
    ];

    /// <summary>Starting curve for a new curve.</summary>
    public static CurvePreset Default => All[1];

    /// <summary>The preset with exactly these points, or null when they have been edited into a custom shape.</summary>
    public static CurvePreset? Match(IReadOnlyList<CurvePoint> points)
    {
        foreach (var preset in All)
        {
            if (SamePoints(preset.Points, points)) return preset;
        }

        return null;
    }

    private static bool SamePoints(IReadOnlyList<CurvePoint> a, IReadOnlyList<CurvePoint> b)
    {
        if (a.Count != b.Count) return false;

        for (var i = 0; i < a.Count; i++)
        {
            if (Math.Abs(a[i].TemperatureC - b[i].TemperatureC) > 0.001 || a[i].Percentage != b[i].Percentage) return false;
        }

        return true;
    }
}
