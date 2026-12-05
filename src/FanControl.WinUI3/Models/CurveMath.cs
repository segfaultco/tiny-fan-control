using System.Collections.Generic;

namespace FanControl.WinUI3.Models;

public static class CurveMath
{
    public const double MinTemperatureC = 0;
    public const double MaxTemperatureC = 100;

    /// <summary>Closest two points may get; the service rejects curves with duplicate temperatures.</summary>
    public const double MinimumGapC = 1;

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
}
