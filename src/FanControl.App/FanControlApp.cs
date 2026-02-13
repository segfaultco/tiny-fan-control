using FanControl.Core.Abstractions;
using FanControl.Core.Models;

namespace FanControl.App;

public sealed class FanControlApp : IAsyncDisposable, IDisposable
{
    private readonly IFanControllerFacade _facade;

    public FanControlApp(IFanControllerFacade facade)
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

        await RefreshAsync(cancellationToken);
        IsRunning = true;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fansTask = _facade.GetAvailableFansAsync();
        var sensorsTask = _facade.GetTemperatureSensorsAsync();

        await Task.WhenAll(fansTask, sensorsTask);

        Fans = fansTask.Result;
        TemperatureSensors = sensorsTask.Result;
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
