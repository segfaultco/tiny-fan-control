using FanControl.App.Persistence;
using FanControl.Core.Models;

namespace FanControl.App.UseCases;

public sealed class ConfigureHardwareUseCase(IFanControlPersister persister)
{
    private IFanControlPersister Persister { get; } = persister ?? throw new ArgumentNullException(nameof(persister));

    public async Task<ConfigureHardwareOutput> ExecuteAsync(
                ConfigureHardwareInput input,
                CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        var persistedState = await Persister.RehydrateAsync().ConfigureAwait(false);

        var fansById = input.Fans.ToDictionary(fan => fan.Id, StringComparer.OrdinalIgnoreCase);
        var sensorsById = input.TemperatureSensors.ToDictionary(sensor => sensor.Id, StringComparer.OrdinalIgnoreCase);

        var fanCurves = persistedState.FanCurves
                    .Select(persistedCurve =>
                    {
                        if (!fansById.TryGetValue(persistedCurve.Fan.Id, out var fan))
                        {
                            return null;
                        }

                        if (!sensorsById.TryGetValue(persistedCurve.Sensor.Id, out var sensor))
                        {
                            return null;
                        }

                        if (!fan.IsControllable)
                        {
                            return null;
                        }

                        return new FanCurve(
                                                    fan,
                                                    sensor,
                                                    persistedCurve.Points,
                                         persistedCurve.TemperatureHysteresisC,
                                         persistedCurve.ProbeIntervalMs);
                    })
                    .OfType<FanCurve>()
                    .GroupBy(curve => curve.Fan.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.Last())
                    .ToArray();

        var persistedBindings = persistedState.FanControllerMappings
                    .ToDictionary(mapping => mapping.fanId, mapping => mapping.controllerId, StringComparer.OrdinalIgnoreCase);

        var fanControllersById = input.FanControllers.ToDictionary(controller => controller.Id, StringComparer.OrdinalIgnoreCase);

        var configuredFans = input.Fans
                    .Select(fan =>
                    {
                        if (!persistedBindings.TryGetValue(fan.Id, out var controllerId))
                        {
                            return fan with { FanController = null };
                        }

                        if (!fanControllersById.TryGetValue(controllerId, out var controller))
                        {
                            return fan with { FanController = null };
                        }

                        return fan with { FanController = controller };
                    })
                    .ToArray();

        var inferredBindings = configuredFans
                    .Where(fan => fan.FanController is not null)
                    .ToDictionary(fan => fan.Id, fan => fan.FanController!.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var fan in configuredFans)
        {
            if (inferredBindings.ContainsKey(fan.Id))
            {
                continue;
            }

            var inferredControllerId = fan.Id.Replace("/fan/", "/control/", StringComparison.OrdinalIgnoreCase);
            if (!fanControllersById.ContainsKey(inferredControllerId))
            {
                continue;
            }

            inferredBindings[fan.Id] = inferredControllerId;
        }

        configuredFans = configuredFans
                    .Select(fan =>
                    {
                        if (!inferredBindings.TryGetValue(fan.Id, out var controllerId))
                        {
                            return fan with { FanController = null };
                        }

                        if (!fanControllersById.TryGetValue(controllerId, out var controller))
                        {
                            return fan with { FanController = null };
                        }

                        return fan with { FanController = controller };
                    })
                    .ToArray();

        return new ConfigureHardwareOutput(configuredFans, fanCurves);
    }
}

public sealed record ConfigureHardwareInput(
            IReadOnlyCollection<FanDevice> Fans,
            IReadOnlyCollection<FanController> FanControllers,
            IReadOnlyCollection<TemperatureSensor> TemperatureSensors);

public sealed record ConfigureHardwareOutput(
            IReadOnlyCollection<FanDevice> Fans,
            IReadOnlyCollection<FanCurve> FanCurves);
