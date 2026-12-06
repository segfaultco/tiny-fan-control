using FanControl.App.Abstractions;
using FanControl.Core.Models;

namespace FanControl.App.UseCases;

/// <summary>
/// Creates a fan curve or replaces one with the same id. A fan follows at most one curve, so the curve's fans are
/// taken out of every other curve.
/// </summary>
public sealed class SaveFanCurveUseCase
{
    public Task<SaveFanCurveOutput> ExecuteAsync(
                SaveFanCurveInput input,
                CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Definition);

        var definition = input.Definition;

        if (string.IsNullOrWhiteSpace(definition.SensorId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(definition.SensorId));
        }

        ArgumentNullException.ThrowIfNull(definition.FanIds);
        ArgumentNullException.ThrowIfNull(definition.Points);

        cancellationToken.ThrowIfCancellationRequested();

        var sensor = input.TemperatureSensors.FirstOrDefault(candidate => string.Equals(candidate.Id, definition.SensorId, StringComparison.OrdinalIgnoreCase));
        if (sensor is null)
        {
            throw new InvalidOperationException($"Temperature sensor '{definition.SensorId}' was not found.");
        }

        var fans = new List<FanDevice>(definition.FanIds.Count);
        foreach (var fanId in definition.FanIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fan = input.Fans.FirstOrDefault(candidate => string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase));
            if (fan is null)
            {
                throw new InvalidOperationException($"Fan '{fanId}' was not found.");
            }

            if (!fan.IsControllable)
            {
                throw new InvalidOperationException($"Fan '{fanId}' is not controllable.");
            }

            // The firmware reads its own sensor; a curve drawn against another one would not be what the fan runs.
            if (fan.FanController is FirmwareCurveController { Shape.SensorId: { } firmwareSensorId }
                && !string.Equals(firmwareSensorId, sensor.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Fan '{fanId}' runs its curve in firmware, which reads sensor '{firmwareSensorId}'; the curve must read it too.");
            }

            fans.Add(fan);
        }

        var fanCurve = new FanCurve(
                definition.Name,
                sensor,
                fans,
                definition.Points,
                definition.TemperatureHysteresisC,
                definition.ProbeIntervalMs,
                definition.Id);

        var fanIds = new HashSet<string>(fans.Select(fan => fan.Id), StringComparer.OrdinalIgnoreCase);
        var replaced = false;
        var fanCurves = new List<FanCurve>(input.FanCurves.Count + 1);

        foreach (var curve in input.FanCurves)
        {
            if (curve.Id == fanCurve.Id)
            {
                // Keep the curve where it was in the list.
                fanCurves.Add(fanCurve);
                replaced = true;
            }
            else if (curve.Fans.Any(fan => fanIds.Contains(fan.Id)))
            {
                fanCurves.Add(curve.WithFans(curve.Fans.Where(fan => !fanIds.Contains(fan.Id))));
            }
            else
            {
                fanCurves.Add(curve);
            }
        }

        if (!replaced)
        {
            fanCurves.Add(fanCurve);
        }

        return Task.FromResult(new SaveFanCurveOutput(fanCurve, fanCurves));
    }
}

public sealed record SaveFanCurveInput(
            FanCurveDefinition Definition,
            IReadOnlyCollection<FanDevice> Fans,
            IReadOnlyCollection<TemperatureSensor> TemperatureSensors,
            IReadOnlyCollection<FanCurve> FanCurves);

public sealed record SaveFanCurveOutput(
            FanCurve FanCurve,
            IReadOnlyCollection<FanCurve> FanCurves);
