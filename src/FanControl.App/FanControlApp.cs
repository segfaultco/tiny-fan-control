using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.App.Abstractions;
using FanControl.App.Hardware;
using FanControl.App.Persistence;
using FanControl.App.UseCases;

namespace FanControl.App;

public sealed class FanControlApp(
    HardwareRuntime hardware,
    IFanControlPersister persister,
    AttachFanControllerUseCase attachFanControllerUseCase,
    SaveFanCurveUseCase saveFanCurveUseCase) : IFanControlApp
{
    private HardwareRuntime Hardware { get; } = hardware ?? throw new ArgumentNullException(nameof(hardware));
    private IFanControlPersister Persister { get; } = persister ?? throw new ArgumentNullException(nameof(persister));
    private AttachFanControllerUseCase AttachFanControllerUseCase { get; } = attachFanControllerUseCase ?? throw new ArgumentNullException(nameof(attachFanControllerUseCase));
    private SaveFanCurveUseCase SaveFanCurveUseCase { get; } = saveFanCurveUseCase ?? throw new ArgumentNullException(nameof(saveFanCurveUseCase));

    // An array, and buffers refilled by every tick (only the tick loop ticks), so that a tick allocates nothing here.
    private FanCurve[] fanCurves = [];
    private readonly List<FanCurve> dueCurves = [];
    private readonly HashSet<string> dueSensorIds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<FanDevice> Fans { get; private set; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<FanController> FanControllers => Hardware.FanControllers;
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors => Hardware.TemperatureSensors;
    public IReadOnlyCollection<FanCurve> FanCurves => fanCurves;

    public FanControlReadiness Readiness { get; private set; } = FanControlReadiness.NotInitialized;

    public async Task<FanCurve> SaveFanCurveAsync(
        FanCurveDefinition definition,
        CancellationToken cancellationToken = default)
    {
        if (Readiness is not FanControlReadiness.Ready)
        {
            throw new InvalidOperationException("The app must be ready before saving a fan curve.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var output = await SaveFanCurveUseCase.ExecuteAsync(new SaveFanCurveInput(
            definition,
            Fans,
            TemperatureSensors,
            FanCurves), cancellationToken).ConfigureAwait(false);

        fanCurves = [.. output.FanCurves];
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

        // The fan's curve last wrote to the old controller: released, it writes to the new one on its next tick.
        foreach (var curve in fanCurves)
        {
            if (curve.Fans.Contains(output.Fan))
            {
                await curve.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // No curve drives the replaced controller any more; leaving it at its last duty would strand its fan.
        if (output.ReplacedController is not null)
        {
            await output.ReplacedController.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }

        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFanCurveAsync(
        Guid curveId,
        CancellationToken cancellationToken = default)
    {
        if (Readiness is not FanControlReadiness.Ready)
        {
            throw new InvalidOperationException("The app must be ready before deleting a fan curve.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        fanCurves = fanCurves
            .Where(curve => curve.Id != curveId)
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
            await Hardware.OpenAsync(cancellationToken).ConfigureAwait(false);
            var (rehydratedFans, rehydratedFanCurves) = await Persister.RehydrateAsync(
                Hardware.Fans,
                Hardware.FanControllers,
                Hardware.TemperatureSensors,
                cancellationToken).ConfigureAwait(false);

            Fans = rehydratedFans;
            fanCurves = [.. rehydratedFanCurves];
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

        await Hardware.UpdateAsync(ReadScope.All, cancellationToken).ConfigureAwait(false);

        foreach (var fan in Fans)
        {
            await fan.Refresh(cancellationToken).ConfigureAwait(false);
        }

        foreach (var sensor in TemperatureSensors)
        {
            await sensor.Refresh(cancellationToken).ConfigureAwait(false);
        }

        CollectDueCurves();
        await ApplyDueCurvesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        CollectDueCurves();
        if (dueCurves.Count == 0)
            return;

        await Hardware.UpdateAsync(ReadScope.Only(dueSensorIds), cancellationToken).ConfigureAwait(false);
        await ApplyDueCurvesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Hands every fan back to its firmware, then saves. An app that never became ready has nothing to save.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (Readiness is FanControlReadiness.Ready)
            {
                await Persister.PersistAsync(Fans, TemperatureSensors, FanCurves, cancellationToken).ConfigureAwait(false);
            }

            Readiness = FanControlReadiness.Stopped;
        }
    }

    /// <summary>
    /// Takes the curves due to probe now, once, so the curves a tick reads hardware for are the curves it applies.
    /// </summary>
    private void CollectDueCurves()
    {
        dueCurves.Clear();
        dueSensorIds.Clear();
        foreach (var curve in fanCurves)
        {
            if (curve.IsProbeDue)
            {
                dueCurves.Add(curve);
                dueSensorIds.Add(curve.Sensor.Id);
            }
        }
    }

    /// <summary>
    /// Applies each due curve on its own. A curve that fails, e.g. because its sensor stopped giving readings, hands
    /// its fans back to their firmware until it works again, and the other curves still run.
    /// </summary>
    /// <exception cref="FanCurvesFailedException">Thrown after every curve ran, when any of them failed.</exception>
    private async Task ApplyDueCurvesAsync(CancellationToken cancellationToken)
    {
        List<Exception>? failures = null;
        foreach (var curve in dueCurves)
        {
            try
            {
                await curve.ApplyAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (failures ??= []).Add(exception);
                await ReleaseAsync(curve, failures, cancellationToken).ConfigureAwait(false);
            }
        }

        if (failures is not null)
            throw new FanCurvesFailedException(failures);
    }

    private static async Task ReleaseAsync(FanCurve curve, List<Exception> failures, CancellationToken cancellationToken)
    {
        try
        {
            await curve.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failures.Add(exception);
        }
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

    public void Dispose() => Hardware.Dispose();

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
