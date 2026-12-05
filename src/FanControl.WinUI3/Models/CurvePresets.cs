using System.Collections.Generic;

namespace FanControl.WinUI3.Models;

public sealed record CurvePreset(string Name, IReadOnlyList<CurvePoint> Points);

public static class CurvePresets
{
    public static IReadOnlyList<CurvePreset> All { get; } =
    [
        new("Silent", [new(40, 20), new(60, 35), new(75, 60), new(85, 100)]),
        new("Balanced", [new(30, 25), new(50, 40), new(65, 65), new(80, 100)]),
        new("Performance", [new(30, 40), new(45, 55), new(60, 80), new(70, 100)]),
        new("Full speed", [new(0, 100)]),
    ];

    /// <summary>Starting curve for a fan that has none yet.</summary>
    public static CurvePreset Default => All[1];
}
