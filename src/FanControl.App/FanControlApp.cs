using FanControl.Core.Diagnostics;
using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.App.Control;
using FanControl.App.Hardware;
using FanControl.App.Persistence;
using FanControl.App.UseCases;

namespace FanControl.App;

public sealed class FanControlApp(HardwareRuntime hardware, IFanControlPersister persister, TimeProvider? time = null) : IFanControlApp
{
    /// <summary>The longest a fan runs at full speed to be identified, whether or not the client that asked is still there.</summary>
    internal static readonly TimeSpan IdentifyLimit = TimeSpan.FromSeconds(60);

    private TimeProvider Time { get; } = time ?? TimeProvider.System;
    private HardwareRuntime Hardware { get; } = hardware ?? throw new ArgumentNullException(nameof(hardware));
    private IFanControlPersister Persister { get; } = persister ?? throw new ArgumentNullException(nameof(persister));
    private ControlPlanner Planner { get; } = new(TimeProvider.System);

    /// <summary>
    /// Every operation takes its turn here: a client's request can arrive in the middle of a tick, and the hardware
    /// sessions, the plan and the curves' state are not thread-safe. Uncontended, taking a turn allocates nothing.
    /// </summary>
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Between a successful <see cref="InitAsync"/> and <see cref="StopAsync"/>.</summary>
    private bool isReady;

    // Arrays, and buffers refilled by every tick, so that a tick allocates nothing here. Arrays are replaced, never
    // changed, so readers outside the gate always see a whole one.
    private FanCurve[] fanCurves = [];
    private CurvePlan[] plans = [];
    private readonly List<CurvePlan> dueCurves = [];
    private readonly HashSet<string> dueSensorIds = new(StringComparer.OrdinalIgnoreCase);

    // Replaced, never changed, like the arrays: clients read it outside the gate.
    private HashSet<string> autoFanIds = new(StringComparer.OrdinalIgnoreCase);
    private string? thermalProfileId;

    /// <summary>The fan running at full speed to be identified. The plan leaves out what drives it meanwhile.</summary>
    private Identification? identification;

    /// <summary>Between <see cref="SuspendAsync"/> and <see cref="ResumeAsync"/>: the fans are released and stay so.</summary>
    private bool suspended;

    public IReadOnlyCollection<FanDevice> Fans { get; private set; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<FanController> FanControllers => Hardware.FanControllers;
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors => Hardware.TemperatureSensors;
    public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles => Hardware.ThermalProfiles;
    public IReadOnlyCollection<BackendStatus> Backends => Hardware.Backends;
    public IReadOnlyCollection<FanCurve> FanCurves => fanCurves;

    public string? IdentifiedFanId => identification?.FanId;

    public FanMode GetFanMode(string fanId) => autoFanIds.Contains(fanId) ? FanMode.Auto : FanMode.Curve;

    public async Task<FanCurve> SaveFanCurveAsync(
        FanCurveDefinition definition,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("saving a fan curve", cancellationToken).ConfigureAwait(false);

        var output = SaveFanCurveUseCase.Execute(new SaveFanCurveInput(
            definition,
            Fans,
            TemperatureSensors,
            FanCurves));

        fanCurves = [.. output.FanCurves];
        await ReplanAsync(cancellationToken).ConfigureAwait(false);
        return output.FanCurve;
    }

    public async Task AttachFanControllerAsync(
        string fanId,
        string controllerId,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("attaching a fan controller", cancellationToken).ConfigureAwait(false);

        AttachFanControllerUseCase.Execute(new AttachFanControllerInput(
            fanId,
            controllerId,
            Fans,
            FanControllers));

        await ReplanAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFanCurveAsync(
        Guid curveId,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("deleting a fan curve", cancellationToken).ConfigureAwait(false);

        fanCurves = fanCurves
            .Where(curve => curve.Id != curveId)
            .ToArray();

        await ReplanAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetFanModeAsync(
        string fanId,
        FanMode mode,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("setting a fan mode", cancellationToken).ConfigureAwait(false);

        var fan = FindControllableFan(fanId);
        var modes = new HashSet<string>(autoFanIds, autoFanIds.Comparer);
        var changed = mode is FanMode.Auto ? modes.Add(fan.Id) : modes.Remove(fan.Id);
        if (changed)
        {
            autoFanIds = modes;
            await ReplanAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetThermalProfileAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("setting a thermal profile", cancellationToken).ConfigureAwait(false);

        var control = ThermalProfiles.FirstOrDefault(candidate => candidate.Contains(profileId))
            ?? throw new InvalidOperationException($"Thermal profile '{profileId}' was not found.");

        await control.SelectAsync(profileId, cancellationToken).ConfigureAwait(false);
        thermalProfileId = control.ActiveProfileId;
        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task IdentifyFanAsync(
        string? fanId,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("identifying a fan", cancellationToken).ConfigureAwait(false);

        var fan = fanId is null ? null : FindControllableFan(fanId);
        if (fan is not null && suspended)
            throw new InvalidOperationException("The machine is going to sleep.");

        // One at a time: two fans at full speed tell nobody which is which.
        await EndIdentificationAsync(cancellationToken).ConfigureAwait(false);
        if (fan?.FanController is not { } controller)
            return;

        identification = new Identification(fan.Id, controller, Time.GetTimestamp());
        plans = PlanCurves();
        try
        {
            await controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
            await controller.RunAtMaximumAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await EndIdentificationAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task InitAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        if (isReady)
            return;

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
        plans = PlanCurves();

        await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
        isReady = true;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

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

        CollectDueCurves(includeIdle: true);
        await ApplyDueCurvesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        if (!suspended)
            await ApplyCurvesUnderGateAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SuspendAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        suspended = true;
        ForgetIdentification();
        foreach (var curve in fanCurves)
        {
            curve.Reset();
        }

        await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        suspended = false;
        await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
        await ApplyCurvesUnderGateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Hands every fan back to its firmware, then saves. An app that never became ready has nothing to save.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        var wasReady = isReady;
        isReady = false;
        ForgetIdentification();
        try
        {
            await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (wasReady)
                await Persister.PersistAsync(CurrentState(), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyCurvesUnderGateAsync(CancellationToken cancellationToken)
    {
        CollectDueCurves(includeIdle: false);
        if (dueCurves.Count > 0)
            await Hardware.UpdateAsync(ReadScope.Only(dueSensorIds), cancellationToken).ConfigureAwait(false);

        await ApplyDueCurvesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes the curves due to probe now, once, so the curves a tick reads hardware for are the curves it applies.
    /// </summary>
    /// <param name="includeIdle">Whether to take a curve that drives no fan too, for clients to see its target.</param>
    private void CollectDueCurves(bool includeIdle)
    {
        dueCurves.Clear();
        dueSensorIds.Clear();
        foreach (var plan in plans)
        {
            if ((includeIdle || plan.Strategies.Length > 0) && plan.Curve.IsProbeDue)
            {
                dueCurves.Add(plan);
                dueSensorIds.Add(plan.Curve.Sensor.Id);
            }
        }
    }

    /// <summary>
    /// Applies each due curve on its own. A curve that fails, e.g. because its sensor stopped giving readings, hands
    /// its fans back to their firmware until it works again, and the other curves still run. So does one whose sensor is
    /// asleep, which is no failure. Also ends an identification that ran its time.
    /// </summary>
    /// <exception cref="FanCurvesFailedException">Thrown after every curve ran, when any of them failed.</exception>
    private async Task ApplyDueCurvesAsync(CancellationToken cancellationToken)
    {
        List<Exception>? failures = null;
        if (identification is { } running && Time.GetElapsedTime(running.Timestamp) >= IdentifyLimit)
        {
            try
            {
                await EndIdentificationAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (failures ??= []).Add(exception); // and the next tick tries again
            }
        }

        foreach (var plan in dueCurves)
        {
            if (plan.Curve.Sensor.IsAsleep)
            {
                await ReleaseAsleepAsync(plan, failures ??= [], cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                await plan.ApplyAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                FanControlMetrics.CurveFailures.Add(1);
                (failures ??= []).Add(exception);
                await ReleaseAsync(plan, failures, cancellationToken).ConfigureAwait(false);
            }
        }

        if (failures is { Count: > 0 })
            throw new FanCurvesFailedException(failures);
    }

    /// <summary>
    /// Hands the fans of a curve whose sensor is asleep back to their firmware, once. They don't go to the curve's lowest
    /// speed instead: a laptop's sleeping GPU shares its fans with a CPU that may be hot.
    /// </summary>
    private static async Task ReleaseAsleepAsync(CurvePlan plan, List<Exception> failures, CancellationToken cancellationToken)
    {
        if (plan.Curve.TargetPercentage is null && !plan.Controllers.Any(controller => controller.IsAcquired))
            return;

        try
        {
            await FanController.ReleaseAllAsync(plan.Controllers, cancellationToken).ConfigureAwait(false);
            plan.Curve.Reset(); // last, so that a release that fails is tried again
        }
        catch (AggregateException exception)
        {
            failures.AddRange(exception.InnerExceptions);
        }
    }

    /// <summary>Hands every fan of <paramref name="plan"/> back to its firmware, as far as that works.</summary>
    private static async Task ReleaseAsync(CurvePlan plan, List<Exception> failures, CancellationToken cancellationToken)
    {
        plan.Curve.Reset();
        try
        {
            await FanController.ReleaseAllAsync(plan.Controllers, cancellationToken).ConfigureAwait(false);
        }
        catch (AggregateException exception)
        {
            failures.AddRange(exception.InnerExceptions);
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
        plans = PlanCurves();
        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);

        var driven = plans.SelectMany(plan => plan.Controllers).ToHashSet();
        var dropped = previous
            .SelectMany(plan => plan.Controllers)
            .Where(controller => controller.IsAcquired && !driven.Contains(controller))
            .Distinct()
            .ToArray();

        await FanController.ReleaseAllAsync(dropped, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Plans the curves, without the fan being identified: nothing else may drive it meanwhile.</summary>
    private CurvePlan[] PlanCurves()
    {
        if (identification is not { } running)
            return Planner.Plan(fanCurves, autoFanIds);

        var leftOut = new HashSet<string>(autoFanIds, autoFanIds.Comparer);
        leftOut.UnionWith(Fans.Where(fan => fan.FanController == running.Controller).Select(fan => fan.Id));
        return Planner.Plan(fanCurves, leftOut);
    }

    /// <summary>
    /// Hands the fan being identified, if any, back to its firmware. The curve that lists it takes it over when it is
    /// next due.
    /// </summary>
    private async Task EndIdentificationAsync(CancellationToken cancellationToken)
    {
        if (identification is not { } running)
            return;

        // Released before it is forgotten, so that a release that fails can be tried again.
        await running.Controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        ForgetIdentification();
    }

    /// <summary>For when every fan is released anyway.</summary>
    private void ForgetIdentification()
    {
        if (identification is null)
            return;

        identification = null;
        plans = PlanCurves();
    }

    private FanDevice FindControllableFan(string fanId)
    {
        var fan = Fans.FirstOrDefault(candidate => string.Equals(candidate.Id, fanId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Fan '{fanId}' was not found.");

        return fan.IsControllable ? fan : throw new InvalidOperationException($"Fan '{fanId}' is not controllable.");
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

    private async ValueTask<Turn> TakeTurnAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Turn(gate);
    }

    private async ValueTask<Turn> TakeTurnWhenReadyAsync(string action, CancellationToken cancellationToken)
    {
        var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);
        if (isReady)
            return turn;

        turn.Dispose();
        throw new InvalidOperationException($"The app must be ready before {action}.");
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
            await Persister.PersistAsync(CurrentState(), cancellationToken).ConfigureAwait(false);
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

    /// <param name="Controller">What drove the fan when it started; the fan can be given another meanwhile.</param>
    private sealed record Identification(string FanId, FanController Controller, long Timestamp);

    /// <summary>The right to run one operation, until it is disposed.</summary>
    private readonly struct Turn(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
