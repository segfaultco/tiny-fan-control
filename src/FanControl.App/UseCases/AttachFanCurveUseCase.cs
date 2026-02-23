using FanControl.App.Persistence;
using FanControl.Core.Models;

namespace FanControl.App.UseCases;

public sealed class AttachFanCurveUseCase(IFanControlPersister persister)
{
    private IFanControlPersister Persister { get; } = persister ?? throw new ArgumentNullException(nameof(persister));

    public async Task<AttachFanCurveOutput> ExecuteAsync(
                AttachFanCurveInput input,
                CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (string.IsNullOrWhiteSpace(input.FanId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(input.FanId));
        }

        if (string.IsNullOrWhiteSpace(input.SensorId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(input.SensorId));
        }

        ArgumentNullException.ThrowIfNull(input.Points);

        cancellationToken.ThrowIfCancellationRequested();

        var fan = input.Fans.FirstOrDefault(candidate => string.Equals(candidate.Id, input.FanId, StringComparison.OrdinalIgnoreCase));
        if (fan is null)
        {
            throw new InvalidOperationException($"Fan '{input.FanId}' was not found.");
        }

        if (!fan.IsControllable)
        {
            throw new InvalidOperationException($"Fan '{input.FanId}' is not controllable.");
        }

        var sensor = input.TemperatureSensors.FirstOrDefault(candidate => string.Equals(candidate.Id, input.SensorId, StringComparison.OrdinalIgnoreCase));
        if (sensor is null)
        {
            throw new InvalidOperationException($"Temperature sensor '{input.SensorId}' was not found.");
        }

        var fanCurve = new FanCurve(
                fan,
                sensor,
                input.Points,
                input.TemperatureHysteresisC,
                input.ProbeIntervalMs);

        var fanCurves = input.FanCurves
                    .Where(curve => !string.Equals(curve.Fan.Id, fan.Id, StringComparison.OrdinalIgnoreCase))
                    .Append(fanCurve)
                    .ToArray();

        await Persister.PersistAsync(new FanControlAppSnapshot
        {
            FanCurves = fanCurves,
            FanControllerMappings = input.Fans
                                .Where(existingFan => existingFan.FanController is not null)
                                .Select(existingFan => (fanId: existingFan.Id, controllerId: existingFan.FanController!.Id))
                                .ToArray()
        }).ConfigureAwait(false);

        return new AttachFanCurveOutput(fanCurve, fanCurves);
    }
}

public sealed record AttachFanCurveInput(
            string FanId,
            string SensorId,
            IEnumerable<(float TemperatureC, int Percentage)> Points,
            float TemperatureHysteresisC,
        int ProbeIntervalMs,
            IReadOnlyCollection<FanDevice> Fans,
            IReadOnlyCollection<TemperatureSensor> TemperatureSensors,
            IReadOnlyCollection<FanCurve> FanCurves);

public sealed record AttachFanCurveOutput(
            FanCurve FanCurve,
            IReadOnlyCollection<FanCurve> FanCurves);
