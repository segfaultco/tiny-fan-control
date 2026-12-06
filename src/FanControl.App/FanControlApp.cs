using FanControl.Core.Diagnostics;
using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.App.Abstractions;
using FanControl.App.Control;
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
    private ControlPlanner Planner { get; } = new(TimeProvider.System);

    /// <summary>
    /// Every operation takes its turn here: a client's request can arrive in the middle of a tick, and the hardware
    /// sessions, the plan and the curves' state are not thread-safe. Uncontended, waiting allocates nothing.
    /// </summary>
    private readonly SemaphoreSlim gate = new(1, 1);

    // Arrays, and buffers refilled by every tick, so that a tick allocates nothing here. Arrays are replaced, never
    // changed, so readers outside the gate always see a whole one.
    private FanCurve[] fanCurves = [];
    private CurvePlan[] plans = [];
    private readonly List<CurvePlan> dueCurves = [];
    private readonly HashSet<string> dueSensorIds = new(StringComparer.OrdinalIgnoreCase);

    // Replaced, never changed, like the arrays: clients read it outside the gate.
    private HashSet<string> autoFanIds = new(StringComparer.OrdinalIgnoreCase);
    private string? thermalProfileId;

    /// <summary>Between <see cref="SuspendAsync"/> and <see cref="ResumeAsync"/>: the fans are released and stay so.</summary>
    private bool suspended;

    public IReadOnlyCollection<FanDevice> Fans { get; private set; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<FanController> FanControllers => Hardware.FanControllers;
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors => Hardware.TemperatureSensors;
    public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles => Hardware.ThermalProfiles;
    public IReadOnlyCollection<BackendStatus> Backends => Hardware.Backends;
    public IReadOnlyCollection<FanCurve> FanCurves => fanCurves;

    public FanControlReadiness Readiness { get; private set; } = FanControlReadiness.NotInitialized;

    public FanMode GetFanMode(string fanId) => autoFanIds.Contains(fanId) ? FanMode.Auto : FanMode.Curve;

    public async Task<FanCurve> SaveFanCurveAsync(
        FanCurveDefinition definition,
        CancellationToken cancellationToken = default)
    {
        await EnterWhenReadyAsync("saving a fan curve", cancellationToken).ConfigureAwait(false);
        try
        {
            var output = await SaveFanCurveUseCase.ExecuteAsync(new SaveFanCurveInput(
                definition,
                Fans,
                TemperatureSensors,
                FanCurves), cancellationToken).ConfigureAwait(false);

            fanCurves = [.. output.FanCurves];
            await ReplanAsync(cancellationToken).ConfigureAwait(false);
            return output.FanCurve;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task AttachFanControllerAsync(
        string fanId,
        string controllerId,
        CancellationToken cancellationToken = default)
    {
        await EnterWhenReadyAsync("attaching a fan controller", cancellationToken).ConfigureAwait(false);
        try
        {
            await AttachFanControllerUseCase.ExecuteAsync(new AttachFanControllerInput(
                fanId,
                controllerId,
                Fans,
                FanControllers), cancellationToken).ConfigureAwait(false);

            await ReplanAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DeleteFanCurveAsync(
        Guid curveId,
        CancellationToken cancellationToken = default)
    {
        await EnterWhenReadyAsync("deleting a fan curve", cancellationToken).ConfigureAwait(false);
        try
        {
            fanCurves = fanCurves
                .Where(curve => curve.Id != curveId)
                .ToArray();

            await ReplanAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SetFanModeAsync(
        string fanId,
        FanMode mode,
        CancellationToken cancellationToken = default)
    {
        await EnterWhenReadyAsync("setting a fan mode", cancellationToken).ConfigureAwait(false);
        try
        {
            var fan = Fans.FirstOrDefault(candidate => string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Fan '{fanId}' was not found.");

            if (!fan.IsControllable)
                throw new InvalidOperationException($"Fan '{fanId}' is not controllable.");

            var modes = new HashSet<string>(autoFanIds, autoFanIds.Comparer);
            var changed = mode is FanMode.Auto ? modes.Add(fan.Id) : modes.Remove(fan.Id);
            if (changed)
            {
                autoFanIds = modes;
                await ReplanAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SetThermalProfileAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        await EnterWhenReadyAsync("setting a thermal profile", cancellationToken).ConfigureAwait(false);
        try
        {
            var control = ThermalProfiles.FirstOrDefault(candidate => candidate.Contains(profileId))
                ?? throw new InvalidOperationException($"Thermal profile '{profileId}' was not found.");

            await control.SelectAsync(profileId, cancellationToken).ConfigureAwait(false);
            thermalProfileId = control.ActiveProfileId;
            await PersistChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Readiness is FanControlReadiness.Ready)
            {
                return;
            }

            Readiness = FanControlReadiness.Initializing;

            await Hardware.OpenAsync(cancellationToken).ConfigureAwait(false);
            var state = await Persister.RehydrateAsync(
                Hardware.Fans,
                Hardware.FanControllers,
                Hardware.TemperatureSensors,
                cancellationToken).ConfigureAwait(false);

            Fans = [.. state.Fans];
            fanCurves = [.. state.FanCurves];
            autoFanIds = new HashSet<string>(state.AutoFanIds, StringComparer.OrdinalIgnoreCase);
            thermalProfileId = state.ThermalProfileId;
            plans = Planner.Plan(fanCurves, autoFanIds);

            await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
            Readiness = FanControlReadiness.Ready;
        }
        catch
        {
            Readiness = FanControlReadiness.Failed;
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (suspended)
                return;

            await Hardware.UpdateAsync(ReadScope.All, cancellationToken).ConfigureAwait(false);

            foreach (var fan in Fans)
            {
                await fan.Refresh(cancellationToken).ConfigureAwait(false);
            }

            foreach (var sensor in TemperatureSensors)
            {
                await sensor.Refresh(cancellationToken).ConfigureAwait(false);
            }

            foreach (var control in ThermalProfiles)
            {
                await control.Refresh(cancellationToken).ConfigureAwait(false);
            }

            CollectDueCurves();
            await ApplyDueCurvesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!suspended)
                await ApplyCurvesUnderGateAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SuspendAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            suspended = true;
            foreach (var curve in fanCurves)
            {
                curve.Reset();
            }

            await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            suspended = false;
            await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
            await ApplyCurvesUnderGateAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Hands every fan back to its firmware, then saves. An app that never became ready has nothing to save.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (Readiness is FanControlReadiness.Ready)
                {
                    await Persister.PersistAsync(CurrentState(), TemperatureSensors, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Readiness = FanControlReadiness.Stopped;
            gate.Release();
        }
    }

    private async Task ApplyCurvesUnderGateAsync(CancellationToken cancellationToken)
    {
        CollectDueCurves();
        if (dueCurves.Count == 0)
            return;

        await Hardware.UpdateAsync(ReadScope.Only(dueSensorIds), cancellationToken).ConfigureAwait(false);
        await ApplyDueCurvesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes the curves due to probe now, once, so the curves a tick reads hardware for are the curves it applies.
    /// </summary>
    private void CollectDueCurves()
    {
        dueCurves.Clear();
        dueSensorIds.Clear();
        foreach (var plan in plans)
        {
            if (plan.Curve.IsProbeDue)
            {
                dueCurves.Add(plan);
                dueSensorIds.Add(plan.Curve.Sensor.Id);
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
        foreach (var plan in dueCurves)
        {
            try
            {
                await ApplyAsync(plan, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                FanControlMetrics.CurveFailures.Add(1);
                (failures ??= []).Add(exception);
                await ReleaseAsync(plan, failures, cancellationToken).ConfigureAwait(false);
            }
        }

        if (failures is not null)
            throw new FanCurvesFailedException(failures);
    }

    private static async Task ApplyAsync(CurvePlan plan, CancellationToken cancellationToken)
    {
        await plan.Curve.UpdateTargetAsync(cancellationToken).ConfigureAwait(false);
        if (plan.Curve.TargetPercentage is not { } target)
            return;

        foreach (var strategy in plan.Strategies)
        {
            await strategy.ApplyAsync(target, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Hands every fan of <paramref name="plan"/> back to its firmware; one that fails doesn't stop the others.</summary>
    private static async Task ReleaseAsync(CurvePlan plan, List<Exception> failures, CancellationToken cancellationToken)
    {
        plan.Curve.Reset();
        foreach (var strategy in plan.Strategies)
        {
            try
            {
                await strategy.Controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(exception);
            }
        }
    }

    /// <summary>
    /// Plans the curves again after a change, saves the change, then hands back to their firmware the controllers the
    /// new plan no longer drives: a deleted curve's fans, a fan the user set to Auto, a controller a fan was moved off.
    /// </summary>
    /// <exception cref="AggregateException">Thrown when some of those controllers could not be released.</exception>
    private async Task ReplanAsync(CancellationToken cancellationToken)
    {
        var previous = plans;
        plans = Planner.Plan(fanCurves, autoFanIds);
        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);

        var driven = plans.SelectMany(plan => plan.Strategies).Select(strategy => strategy.Controller).ToHashSet();
        var dropped = previous
            .SelectMany(plan => plan.Strategies)
            .Select(strategy => strategy.Controller)
            .Where(controller => controller.IsAcquired && !driven.Contains(controller))
            .Distinct();

        List<Exception>? failures = null;
        foreach (var controller in dropped)
        {
            try
            {
                await controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is not null)
            throw new AggregateException("Some fans could not be handed back to their firmware.", failures);
    }

    /// <summary>Selects the thermal profile the user chose, if it is still there.</summary>
    private async Task SelectThermalProfileAsync(CancellationToken cancellationToken)
    {
        if (thermalProfileId is null
            || ThermalProfiles.FirstOrDefault(control => control.Contains(thermalProfileId)) is not { } control)
        {
            return;
        }

        await control.SelectAsync(thermalProfileId, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnterWhenReadyAsync(string action, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (Readiness is not FanControlReadiness.Ready)
        {
            gate.Release();
            throw new InvalidOperationException($"The app must be ready before {action}.");
        }
    }

    private FanControlState CurrentState() => new(Fans, fanCurves, [.. autoFanIds], thermalProfileId);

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
            await Persister.PersistAsync(CurrentState(), TemperatureSensors, cancellationToken).ConfigureAwait(false);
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
        Hardware.Dispose();
        gate.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
