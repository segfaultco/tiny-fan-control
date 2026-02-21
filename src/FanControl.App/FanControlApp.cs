using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using FanControl.App.Abstractions;

namespace FanControl.App;

public sealed class FanControlApp : IFanControlApp
{
    private readonly IHardwareProviderFacade _facade;

    public FanControlApp(IHardwareProviderFacade facade)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
    }

    public IReadOnlyCollection<FanDevice> Fans { get; private set; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; private set; } = Array.Empty<TemperatureSensor>();
    public bool IsRunning { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Enumerate available devices from the facade (do not refresh values here)
        var fansTask = _facade.GetFansAsync();
        var fanControllersTask = _facade.GetFanControllersAsync();
        var sensorsTask = _facade.GetTemperatureSensorsAsync();

        await Task.WhenAll(fansTask, fanControllersTask, sensorsTask);

        var fanControllersById = fanControllersTask.Result
            .ToDictionary(controller => controller.Id, StringComparer.OrdinalIgnoreCase);

        var fans = fansTask.Result
            .Select(fan =>
            {
                var predictedControllerId = fan.Id.Replace("/fan/", "/control/", StringComparison.OrdinalIgnoreCase);
                fanControllersById.TryGetValue(predictedControllerId, out var fanController);
                return fan with { FanController = fanController };
            })
            .ToArray();

        Fans = fans;
        TemperatureSensors = sensorsTask.Result;

        IsRunning = true;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Refresh values for already-enumerated devices only. Do not re-enumerate.
        var refreshTasks = new List<Task>();

        foreach (var fan in Fans)
        {
            refreshTasks.Add(fan.Refresh(cancellationToken));
        }

        foreach (var sensor in TemperatureSensors)
        {
            refreshTasks.Add(sensor.Refresh(cancellationToken));
        }

        await Task.WhenAll(refreshTasks);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IsRunning = false;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_facade is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_facade is IAsyncDisposable asyncDisposable)
        {
            return asyncDisposable.DisposeAsync();
        }

        Dispose();
        return ValueTask.CompletedTask;
    }
}
