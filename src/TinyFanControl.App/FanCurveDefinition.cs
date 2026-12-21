using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

/// <summary>
/// Everything needed to create or replace a fan curve.
/// </summary>
/// <param name="Id">The curve to replace, or <see langword="null"/> to create a new one.</param>
/// <param name="Name">The curve's display name.</param>
/// <param name="SensorId">The temperature sensor the curve reads.</param>
/// <param name="FanIds">
/// The fans the curve drives. A fan follows at most one curve, so these fans leave any other curve they were in.
/// </param>
/// <param name="Points">The curve points as <c>(TemperatureC, Percentage)</c> tuples.</param>
/// <param name="TemperatureHysteresisC">Temperature hysteresis in °C: at most <see cref="FanCurve.MaximumTemperatureHysteresisC"/>.</param>
/// <param name="ProbeIntervalMs">
/// Interval between sensor probes, in milliseconds: from <see cref="FanCurve.MinimumProbeIntervalMs"/> to
/// <see cref="FanCurve.MaximumProbeIntervalMs"/>.
/// </param>
public sealed record FanCurveDefinition(
    Guid? Id,
    string Name,
    string SensorId,
    IReadOnlyCollection<string> FanIds,
    IReadOnlyCollection<(float TemperatureC, int Percentage)> Points,
    float TemperatureHysteresisC = FanCurve.DefaultTemperatureHysteresisC,
    int ProbeIntervalMs = FanCurve.DefaultProbeIntervalMs);
