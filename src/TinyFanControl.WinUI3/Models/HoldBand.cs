using System;
using System.Collections.Generic;

namespace TinyFanControl.WinUI3.Models;

/// <summary>
/// The temperatures a curve's hysteresis holds the fan speed over: the speed was set at <paramref name="CenterC"/> and
/// stays until the reading is <paramref name="HysteresisC"/> away from it, either way.
/// </summary>
/// <param name="ReadingC">What the sensor reads now.</param>
/// <param name="Percentage">The speed held, in percent.</param>
/// <param name="CoolerPercentage">The speed the curve gives where the band ends on the cool side.</param>
/// <param name="WarmerPercentage">The speed the curve gives where the band ends on the warm side.</param>
/// <param name="NextPercentage">The speed the curve gives at the reading, which is what a step sets.</param>
public sealed record HoldBand(
    double CenterC,
    double HysteresisC,
    double ReadingC,
    double Percentage,
    double CoolerPercentage,
    double WarmerPercentage,
    double NextPercentage)
{
    /// <summary>How finely hysteresis is dragged, in °C. Typing it can be finer.</summary>
    public const double StepC = 0.5;

    public double LowC => CenterC - HysteresisC;

    public double HighC => CenterC + HysteresisC;

    public bool IsOff => HysteresisC <= 0;

    /// <summary>Strictly inside the band, as the service has it.</summary>
    public bool Holds(double temperatureC) => Math.Abs(temperatureC - CenterC) < HysteresisC;

    public HoldState State
    {
        get
        {
            if (IsOff) return HoldState.Off;
            if (Holds(ReadingC)) return HoldState.Holding;

            // A step to the same speed is no step to the user.
            var change = Math.Round(NextPercentage) - Math.Round(Percentage);
            return change > 0 ? HoldState.SpeedingUp : change < 0 ? HoldState.SlowingDown : HoldState.Holding;
        }
    }

    public static HoldBand Create(IReadOnlyList<CurvePoint> points, double centerC, double hysteresisC, double readingC) => new(
        centerC,
        hysteresisC,
        readingC,
        CurveMath.Evaluate(points, centerC),
        CurveMath.Evaluate(points, centerC - hysteresisC),
        CurveMath.Evaluate(points, centerC + hysteresisC),
        CurveMath.Evaluate(points, readingC));
}

public enum HoldState
{
    /// <summary>No hysteresis: the speed follows every reading.</summary>
    Off,

    /// <summary>The reading is inside the band, so the speed stays.</summary>
    Holding,

    /// <summary>The reading left the band, and the service's next read raises the speed.</summary>
    SpeedingUp,

    /// <summary>The reading left the band, and the service's next read lowers the speed.</summary>
    SlowingDown,
}
