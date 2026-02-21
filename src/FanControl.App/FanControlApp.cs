using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using FanControl.App.Abstractions;
using FanControl.App.Persistence;

namespace FanControl.App;

public sealed class FanControlApp(IHardwareProviderFacade facade, IFanControlPersister fanControlAppPersister) : IFanControlApp
{
    private IHardwareProviderFacade Facade { get; } = facade ?? throw new ArgumentNullException(nameof(facade));
    private IFanControlPersister FanControlAppPersister { get; } = fanControlAppPersister ?? throw new ArgumentNullException(nameof(fanControlAppPersister));

    private IReadOnlyCollection<FanDevice> Fans { get; set; } = Array.Empty<FanDevice>();
    private IReadOnlyCollection<FanController> FanControllers { get; set; } = Array.Empty<FanController>();
    private IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; set; } = Array.Empty<TemperatureSensor>();
    private IReadOnlyCollection<FanCurve> FanCurves { get; set; } = Array.Empty<FanCurve>();

    public bool IsRunning { get; private set; }

    public Task<IReadOnlyCollection<FanDevice>> RetrieveFansAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Fans);
    }

    public Task<IReadOnlyCollection<FanCurve>> RetrieveFanCurvesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReconcilePersistedFanCurvesWithHardware(FanCurves, Fans, TemperatureSensors));
    }

    public Task<IReadOnlyCollection<FanController>> RetrieveFanControllersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(FanControllers);
    }

    public Task<IReadOnlyCollection<TemperatureSensor>> RetrieveTemperatureSensorsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TemperatureSensors);
    }

    public async Task<FanCurve> AttachFanCurve(
        string fanId,
        string sensorId,
        IEnumerable<(float TemperatureC, int Percentage)> points,
        float temperatureHysteresisC = 0f,
        CancellationToken cancellationToken = default)
    {
        if (!IsRunning)
        {
            throw new InvalidOperationException("The app must be started before attaching a fan curve.");
        }

        if (string.IsNullOrWhiteSpace(fanId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(fanId));
        }

        if (string.IsNullOrWhiteSpace(sensorId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(sensorId));
        }

        ArgumentNullException.ThrowIfNull(points);

        cancellationToken.ThrowIfCancellationRequested();

        var fan = Fans.FirstOrDefault(candidate => string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase));
        if (fan is null)
        {
            throw new InvalidOperationException($"Fan '{fanId}' was not found.");
        }

        if (!fan.IsControllable)
        {
            throw new InvalidOperationException($"Fan '{fanId}' is not controllable.");
        }

        var sensor = TemperatureSensors.FirstOrDefault(candidate => string.Equals(candidate.Id, sensorId, StringComparison.OrdinalIgnoreCase));
        if (sensor is null)
        {
            throw new InvalidOperationException($"Temperature sensor '{sensorId}' was not found.");
        }

        var normalizedPoints = points.ToArray();
        var fanCurve = new FanCurve(fan, sensor, normalizedPoints, temperatureHysteresisC);

        FanCurves = FanCurves
            .Where(curve => !string.Equals(curve.Fan.Id, fan.Id, StringComparison.OrdinalIgnoreCase))
            .Append(fanCurve)
            .ToArray();

        await PersistConfiguration(cancellationToken).ConfigureAwait(false);

        return fanCurve;
    }

    public Task PersistConfiguration(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return FanControlAppPersister.PersistAsync(FanCurves.ToList());
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Enumerate available devices from the facade (do not refresh values here)
        var fansTask = Facade.GetFansAsync();
        var fanControllersTask = Facade.GetFanControllersAsync();
        var sensorsTask = Facade.GetTemperatureSensorsAsync();
        var persistedCurvesTask = FanControlAppPersister.RehydrateAsync();

        await Task.WhenAll(fansTask, fanControllersTask, sensorsTask, persistedCurvesTask);

        Fans = fansTask.Result;
        FanControllers = fanControllersTask.Result;
        TemperatureSensors = sensorsTask.Result;
        FanCurves = persistedCurvesTask.Result;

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

    private static IReadOnlyCollection<FanCurve> ReconcilePersistedFanCurvesWithHardware(
        IEnumerable<FanCurve> persistedCurves,
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors)
    {
        var fansById = fans.ToDictionary(fan => fan.Id, StringComparer.OrdinalIgnoreCase);
        var sensorsById = sensors.ToDictionary(sensor => sensor.Id, StringComparer.OrdinalIgnoreCase);

        return persistedCurves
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
                    persistedCurve.TemperatureHysteresisC);
            })
            .OfType<FanCurve>()
            .GroupBy(curve => curve.Fan.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToArray();
    }

    public void Dispose()
    {
        if (Facade is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Facade is IAsyncDisposable asyncDisposable)
        {
            return asyncDisposable.DisposeAsync();
        }

        Dispose();
        return ValueTask.CompletedTask;
    }
}
