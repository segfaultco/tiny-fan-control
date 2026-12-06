using FanControl.App.Abstractions;
using FanControl.App.Hardware;
using FanControl.Core.Models;

namespace FanControl.Service.Tests;

/// <summary>An app that only counts the calls the service makes; <see cref="CurvesFail"/> makes every apply fail.</summary>
internal sealed class FakeFanControlApp : IFanControlApp
{
    public bool CurvesFail { get; init; }

    public IReadOnlyCollection<FanDevice> Fans { get; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<FanController> FanControllers { get; } = Array.Empty<FanController>();
    public IReadOnlyCollection<FanCurve> FanCurves { get; } = Array.Empty<FanCurve>();
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; } = Array.Empty<TemperatureSensor>();
    public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles { get; } = Array.Empty<ThermalProfileControl>();
    public IReadOnlyCollection<BackendStatus> Backends { get; init; } = Array.Empty<BackendStatus>();
    public FanControlReadiness Readiness { get; private set; } = FanControlReadiness.NotInitialized;

    public int InitCallCount { get; private set; }
    public int RefreshCallCount { get; private set; }
    public int ApplyCurvesCallCount { get; private set; }
    public int SuspendCallCount { get; private set; }
    public int ResumeCallCount { get; private set; }
    public int StopCallCount { get; private set; }

    public Task<FanCurve> SaveFanCurveAsync(FanCurveDefinition definition, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task AttachFanControllerAsync(string fanId, string controllerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task DeleteFanCurveAsync(Guid curveId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public FanMode GetFanMode(string fanId) => FanMode.Curve;

    public Task SetFanModeAsync(string fanId, FanMode mode, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SetThermalProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task InitAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        InitCallCount++;
        Readiness = FanControlReadiness.Ready;
        return Task.CompletedTask;
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RefreshCallCount++;
        return ApplyCurves();
    }

    public Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyCurvesCallCount++;
        return ApplyCurves();
    }

    public Task SuspendAsync(CancellationToken cancellationToken = default)
    {
        SuspendCallCount++;
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        ResumeCallCount++;
        return ApplyCurves();
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopCallCount++;
        Readiness = FanControlReadiness.Stopped;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task ApplyCurves() =>
        CurvesFail ? Task.FromException(new FanCurvesFailedException([new InvalidOperationException("No reading.")])) : Task.CompletedTask;
}
