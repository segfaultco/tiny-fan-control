using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using FanControl.App.Abstractions;
using FanControl.App.Persistence;
using FanControl.App.UseCases;

namespace FanControl.App;

public sealed class FanControlApp(
    IHardwareProviderFacade facade,
    IFanControlPersister persister,
    EnumerateHardwareUseCase enumerateHardwareUseCase,
    ConfigureHardwareUseCase configureHardwareUseCase,
    AttachFanControllerUseCase attachFanControllerUseCase,
    AttachFanCurveUseCase attachFanCurveUseCase) : IFanControlApp
{
    private IHardwareProviderFacade Facade { get; } = facade ?? throw new ArgumentNullException(nameof(facade));
    private IFanControlPersister Persister { get; } = persister ?? throw new ArgumentNullException(nameof(persister));
    private EnumerateHardwareUseCase EnumerateHardwareUseCase { get; } = enumerateHardwareUseCase ?? throw new ArgumentNullException(nameof(enumerateHardwareUseCase));
    private ConfigureHardwareUseCase ConfigureHardwareUseCase { get; } = configureHardwareUseCase ?? throw new ArgumentNullException(nameof(configureHardwareUseCase));
    private AttachFanControllerUseCase AttachFanControllerUseCase { get; } = attachFanControllerUseCase ?? throw new ArgumentNullException(nameof(attachFanControllerUseCase));
    private AttachFanCurveUseCase AttachFanCurveUseCase { get; } = attachFanCurveUseCase ?? throw new ArgumentNullException(nameof(attachFanCurveUseCase));

    public IReadOnlyCollection<FanDevice> Fans { get; private set; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<FanController> FanControllers { get; private set; } = Array.Empty<FanController>();
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; private set; } = Array.Empty<TemperatureSensor>();
    public IReadOnlyCollection<FanCurve> FanCurves { get; private set; } = Array.Empty<FanCurve>();

    public FanControlReadiness Readiness { get; private set; } = FanControlReadiness.NotInitialized;

    public async Task<FanCurve> AttachFanCurveAsync(
        string fanId,
        string sensorId,
        IEnumerable<(float TemperatureC, int Percentage)> points,
        float temperatureHysteresisC = FanCurve.DefaultTemperatureHysteresisC,
        int probeIntervalMs = FanCurve.DefaultProbeIntervalMs,
        CancellationToken cancellationToken = default)
    {
        if (Readiness is not FanControlReadiness.Ready)
        {
            throw new InvalidOperationException("The app must be ready before attaching a fan curve.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var output = await AttachFanCurveUseCase.ExecuteAsync(new AttachFanCurveInput(
            fanId,
            sensorId,
            points,
            temperatureHysteresisC,
            probeIntervalMs,
            Fans,
            TemperatureSensors,
            FanCurves), cancellationToken).ConfigureAwait(false);

        FanCurves = output.FanCurves;
        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);
        return output.FanCurve;
    }

    public async Task AttachFanControllerAsync(
        string fanId,
        string controllerId,
        CancellationToken cancellationToken = default)
    {
        if (Readiness is not FanControlReadiness.Ready)
        {
            throw new InvalidOperationException("The app must be ready before attaching a fan controller.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var output = await AttachFanControllerUseCase.ExecuteAsync(new AttachFanControllerInput(
            fanId,
            controllerId,
            Fans,
            FanControllers), cancellationToken).ConfigureAwait(false);

        Fans = output.Fans;
        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DetachFanCurveAsync(
        string fanId,
        CancellationToken cancellationToken = default)
    {
        if (Readiness is not FanControlReadiness.Ready)
        {
            throw new InvalidOperationException("The app must be ready before detaching a fan curve.");
        }

        if (string.IsNullOrWhiteSpace(fanId))
        {
            throw new ArgumentException("Value cannot be null or whitespace.", nameof(fanId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        FanCurves = FanCurves
            .Where(curve => !string.Equals(curve.Fan.Id, fanId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task InitAsync(CancellationToken cancellationToken = default)
    {
        if (Readiness is FanControlReadiness.Ready)
        {
            return;
        }

        Readiness = FanControlReadiness.Initializing;
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var enumerateResult = await EnumerateHardwareUseCase.ExecuteAsync(new EnumerateHardwareInput(), cancellationToken).ConfigureAwait(false);
            var (rehydratedFans, rehydratedFanCurves) = await Persister.RehydrateAsync(
                enumerateResult.Fans,
                enumerateResult.FanControllers,
                enumerateResult.TemperatureSensors,
                cancellationToken).ConfigureAwait(false);

            FanControllers = enumerateResult.FanControllers;
            TemperatureSensors = enumerateResult.TemperatureSensors;

            var configureResult = await ConfigureHardwareUseCase.ExecuteAsync(
                new ConfigureHardwareInput(rehydratedFans, enumerateResult.FanControllers),
                cancellationToken).ConfigureAwait(false);

            Fans = configureResult.Fans;
            FanCurves = rehydratedFanCurves;
            Readiness = FanControlReadiness.Ready;
        }
        catch
        {
            Readiness = FanControlReadiness.Failed;
            throw;
        }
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

        foreach (var curve in FanCurves)
        {
            refreshTasks.Add(curve.ApplyAsync(cancellationToken));
        }

        await Task.WhenAll(refreshTasks).ConfigureAwait(false);
    }

    public async Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var curve in FanCurves)
        {
            await curve.ApplyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await Persister.PersistAsync(Fans, TemperatureSensors, FanCurves, cancellationToken).ConfigureAwait(false);

        Readiness = FanControlReadiness.Stopped;
    }

    /// <summary>
    /// Saves right after a change. Saving only in <see cref="StopAsync"/> lost every edit made since start when the
    /// process crashed, was killed, or ran out of time during a Windows shutdown.
    /// </summary>
    /// <remarks>
    /// A save that still fails after the persister's retries leaves the change in effect in memory;
    /// <see cref="StopAsync"/> saves it again.
    /// </remarks>
    private async Task PersistChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Persister.PersistAsync(Fans, TemperatureSensors, FanCurves, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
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
