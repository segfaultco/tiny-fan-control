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
/// <param name="Points">The curve points as <c>(TemperatureC, Percentage)</c> tuples: at most <see cref="FanCurve.MaxPoints"/>.</param>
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
    int ProbeIntervalMs = FanCurve.DefaultProbeIntervalMs)
{
    /// <summary>Creates the curve on the devices the definition names, among those the machine has.</summary>
    /// <exception cref="ArgumentException">Thrown when the definition is not valid.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the sensor or a fan is unknown, or the curve can't drive a fan.</exception>
    internal FanCurve CreateCurve(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors,
        TimeProvider? time = null)
    {
        if (string.IsNullOrWhiteSpace(SensorId))
            throw new ArgumentException("A fan curve needs a temperature sensor.", nameof(SensorId));

        ArgumentNullException.ThrowIfNull(FanIds);
        ArgumentNullException.ThrowIfNull(Points);

        var sensor = sensors.FirstOrDefault(candidate => string.Equals(candidate.Id, SensorId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Temperature sensor '{SensorId}' was not found.");

        var driven = new List<FanDevice>(FanIds.Count);
        foreach (var fanId in FanIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fan = fans.GetControllable(fanId);

            // The firmware reads its own sensor; a curve drawn against another one would not be what the fan runs.
            if (fan.FanController is FirmwareCurveController { Shape.SensorId: { } firmwareSensorId }
                && !string.Equals(firmwareSensorId, sensor.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Fan '{fanId}' runs its curve in firmware, which reads sensor '{firmwareSensorId}'; the curve must read it too.");
            }

            driven.Add(fan);
        }

        var name = string.IsNullOrWhiteSpace(Name) && driven.Count > 0 ? FanCurve.DefaultNameFor(driven[0]) : Name;
        return new FanCurve(name, sensor, driven, Points, TemperatureHysteresisC, ProbeIntervalMs, Id, time);
    }
}
