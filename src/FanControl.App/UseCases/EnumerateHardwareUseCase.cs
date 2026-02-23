using FanControl.Core.Abstractions;
using FanControl.Core.Models;

namespace FanControl.App.UseCases;

public sealed class EnumerateHardwareUseCase(IHardwareProviderFacade facade)
{
    private IHardwareProviderFacade Facade { get; } = facade ?? throw new ArgumentNullException(nameof(facade));

    public async Task<EnumerateHardwareOutput> ExecuteAsync(
         EnumerateHardwareInput input,
         CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        var fansTask = Facade.GetFansAsync();
        var fanControllersTask = Facade.GetFanControllersAsync();
        var sensorsTask = Facade.GetTemperatureSensorsAsync();

        await Task.WhenAll(fansTask, fanControllersTask, sensorsTask).ConfigureAwait(false);

        return new EnumerateHardwareOutput(
                fansTask.Result,
                fanControllersTask.Result,
                sensorsTask.Result);
    }
}

public sealed record EnumerateHardwareInput;

public sealed record EnumerateHardwareOutput(
        IReadOnlyCollection<FanDevice> Fans,
        IReadOnlyCollection<FanController> FanControllers,
        IReadOnlyCollection<TemperatureSensor> TemperatureSensors);
