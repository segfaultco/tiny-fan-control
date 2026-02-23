using FanControl.Core.Models;

namespace FanControl.App.UseCases;

public sealed class ConfigureHardwareUseCase
{
    public Task<ConfigureHardwareOutput> ExecuteAsync(
                ConfigureHardwareInput input,
                CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        var fanControllersById = input.FanControllers
                    .GroupBy(controller => controller.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

        var configuredFans = input.Fans
                    .GroupBy(fan => fan.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.Last())
                    .Select(fan =>
                    {
                        if (fan.FanController is not null)
                        {
                            return fan;
                        }

                        var inferredControllerId = fan.Id.Replace("/fan/", "/control/", StringComparison.OrdinalIgnoreCase);
                        if (!fanControllersById.TryGetValue(inferredControllerId, out var controller))
                        {
                            return fan;
                        }

                        return fan with { FanController = controller };
                    })
                    .ToArray();

        return Task.FromResult(new ConfigureHardwareOutput(configuredFans));
    }
}

public sealed record ConfigureHardwareInput(
            IReadOnlyCollection<FanDevice> Fans,
            IReadOnlyCollection<FanController> FanControllers);

public sealed record ConfigureHardwareOutput(
            IReadOnlyCollection<FanDevice> Fans);
