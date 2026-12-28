using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.App.Control;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

/// <param name="hardware">The hardware it drives.</param>
/// <param name="stateStore">Saves and restores what the user chose.</param>
/// <param name="time">The clock; tests pass one they move.</param>
/// <param name="logger">Where it logs.</param>
/// <param name="discovery">Finds the fan controls of hardware no backend knows, or <see langword="null"/> where it can't.</param>
public sealed partial class TinyFanControlApp(
    HardwareRuntime hardware,
    IAppStateStore stateStore,
    TimeProvider? time = null,
    ILogger<TinyFanControlApp>? logger = null,
    IFanDiscovery? discovery = null) : ITinyFanControlApp
{
    /// <summary>The longest a fan runs at full speed to be identified, whether or not the client that asked is still there.</summary>
    internal static readonly TimeSpan IdentifyLimit = TimeSpan.FromSeconds(60);

    /// <summary>How soon an overdue curve is tried again, unless it probes more often than that.</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(FanCurve.DefaultProbeIntervalMs);

    private TimeProvider Time { get; } = time ?? TimeProvider.System;
    private HardwareRuntime Hardware { get; } = hardware ?? throw new ArgumentNullException(nameof(hardware));
    private IAppStateStore StateStore { get; } = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
    private ILogger Logger { get; } = logger ?? (ILogger)NullLogger.Instance;
    private ControlPlanner Planner { get; } = new(time ?? TimeProvider.System, logger ?? (ILogger)NullLogger.Instance);
    private ReadingHistory History { get; } = new(time);

    /// <summary>
    /// Every operation takes its turn here: a client's request can arrive in the middle of a tick, and the hardware
    /// sessions, the plan and the curves' state are not thread-safe. Uncontended, taking a turn allocates nothing.
    /// </summary>
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>
    /// Sleeping and waking take their turn here first, so that they happen in the order they came. A suspend can't wait for
    /// a discovery run under <see cref="gate"/>, which the run needs to end: a resume that came meanwhile would overtake it,
    /// and the fans would stay released with the machine awake.
    /// </summary>
    private readonly SemaphoreSlim powerGate = new(1, 1);

    /// <summary>Between a successful <see cref="InitAsync"/> and <see cref="StopAsync"/>.</summary>
    private bool isReady;

    // Arrays, and buffers refilled by every tick, so that a tick allocates nothing here. Arrays are replaced, never
    // changed, so readers outside the gate always see a whole one.
    private FanCurve[] fanCurves = [];
    private CurvePlan[] plans = [];
    private readonly List<CurvePlan> dueCurves = [];
    private readonly HashSet<string> dueDeviceIds = new(StringComparer.OrdinalIgnoreCase);

    // Replaced, never changed, like the arrays: clients read it outside the gate.
    private HashSet<string> autoFanIds = new(StringComparer.OrdinalIgnoreCase);
    private string? thermalProfileId;

    /// <summary>The fan running at full speed to be identified. The plan leaves out what drives it meanwhile.</summary>
    private Identification? identification;

    /// <summary>Between <see cref="SuspendAsync"/> and <see cref="ResumeAsync"/>: the fans are released and stay so.</summary>
    private bool suspended;

    /// <summary>While a discovery test runs: the fans are released and stay so, because nothing else may drive its fan.</summary>
    private bool discoveryHoldsFans;

    /// <summary>
    /// Whether the curves may drive the fans now. Who drives a fan, in one place: the curves while this holds; its firmware
    /// while the app isn't ready, the machine sleeps or a discovery test holds the fans, each handed back through
    /// <see cref="ReleaseAllFansAsync"/>; meanwhile an identification takes its one fan out of the plan. Once stopped, a
    /// late request or wake must not take them back.
    /// </summary>
    private bool MayDrive => IsAwake && !discoveryHoldsFans;

    /// <summary>Whether the hardware may be read: the app is ready, and the machine isn't going to sleep.</summary>
    private bool IsAwake => isReady && !suspended;

    public event Action? WakeRequested;

    public TimeSpan NextTickDelay
    {
        get
        {
            if (!MayDrive)
                return TimeSpan.MaxValue;

            // A tick ends an identification that ran its time, and hands back a fan that was left behind.
            var earliest = identification is null && !IsAnyFanLeftBehind() ? TimeSpan.MaxValue : RetryInterval;
            foreach (var plan in plans)
            {
                var remaining = plan.TimeUntilDue;
                if (remaining <= TimeSpan.Zero)
                {
                    // Not at once: a curve that fails or whose sensor sleeps is overdue after every tick, and would spin
                    // the daemon. A new curve waits for the others' next tick, and stays in step with them.
                    var interval = TimeSpan.FromMilliseconds(plan.Curve.ProbeIntervalMs);
                    remaining = interval < RetryInterval ? interval : RetryInterval;
                }

                if (remaining < earliest)
                    earliest = remaining;
            }

            return earliest;
        }
    }

    public IReadOnlyCollection<FanDevice> Fans => Hardware.Fans;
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

        var saved = definition.CreateCurve(Fans, TemperatureSensors, Time);
        ReplaceCurves(Put(fanCurves, saved));
        await ReplanAsync(cancellationToken).ConfigureAwait(false);
        return saved;
    }

    /// <summary>
    /// Puts <paramref name="saved"/> in the place of the curve with its id, or last. A fan follows at most one curve, so
    /// its fans are taken out of every other one.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the curve is new and there are <see cref="TinyFanControlState.MaxFanCurves"/> already.</exception>
    internal static FanCurve[] Put(FanCurve[] curves, FanCurve saved)
    {
        var isNew = curves.All(curve => curve.Id != saved.Id);
        if (isNew && curves.Length >= TinyFanControlState.MaxFanCurves)
            throw new InvalidOperationException($"There can be at most {TinyFanControlState.MaxFanCurves} fan curves. Delete one first.");

        var taken = saved.Fans.Select(fan => fan.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var updated = curves.Select(curve =>
            curve.Id == saved.Id ? saved
            : curve.Fans.Any(fan => taken.Contains(fan.Id)) ? curve.WithFans(curve.Fans.Where(fan => !taken.Contains(fan.Id)))
            : curve);

        return isNew ? [.. updated, saved] : [.. updated];
    }

    public async Task DeleteFanCurveAsync(
        Guid curveId,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("deleting a fan curve", cancellationToken).ConfigureAwait(false);

        ReplaceCurves([.. fanCurves.Where(curve => curve.Id != curveId)]);
        await ReplanAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces the curves, and ends <see cref="FanMode.Auto"/> for every fan whose curve changed.</summary>
    private void ReplaceCurves(FanCurve[] updated)
    {
        var stillAuto = autoFanIds
            .Where(fanId => CurveOf(fanCurves, fanId) == CurveOf(updated, fanId))
            .ToHashSet(autoFanIds.Comparer);

        fanCurves = updated;
        autoFanIds = stillAuto;

        static Guid? CurveOf(FanCurve[] curves, string fanId) => curves
            .FirstOrDefault(curve => curve.Fans.Any(fan => fan.Id.Equals(fanId, StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    public async Task SetFanModeAsync(
        string fanId,
        FanMode mode,
        CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("setting a fan mode", cancellationToken).ConfigureAwait(false);

        var fan = Fans.GetControllable(fanId);
        var modes = new HashSet<string>(autoFanIds, autoFanIds.Comparer);
        var changed = mode is FanMode.Auto ? modes.Add(fan.Id) : modes.Remove(fan.Id);
        if (changed || fan.FanController is { IsReleaseOwed: true })
        {
            autoFanIds = modes;
            await ReplanAsync(cancellationToken, fan.FanController).ConfigureAwait(false);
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

        var fan = fanId is null ? null : Fans.GetControllable(fanId);

        // A client ends only its own: the check of the headers hands its fan back itself.
        if (fan is null && identification is { ByCheck: true })
            return;
        if (fan is not null && suspended)
            throw new InvalidOperationException("The machine is going to sleep.");
        if (fan is not null && discoveryHoldsFans)
            throw new InvalidOperationException("A fan control is being tested; nothing else may drive a fan meanwhile.");

        // One at a time: two fans at full speed tell nobody which is which. A client's goes first, and ends the check.
        await EndIdentificationAsync(cancellationToken).ConfigureAwait(false);
        if (fan?.FanController is not { } controller)
            return;

        await RunAtFullSpeedAsync(new Identification(fan.Id, controller, Time.GetTimestamp()), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the fan of <paramref name="running"/> at full speed, out of its curve, until it is handed back.</summary>
    private async Task RunAtFullSpeedAsync(Identification running, CancellationToken cancellationToken)
    {
        SetIdentification(running);
        try
        {
            await running.Controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
            await running.Controller.RunAtMaximumAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await EndIdentificationAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<string> DescribeHardwareAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("describing the hardware", cancellationToken).ConfigureAwait(false);

        return Hardware.Describe();
    }

    public async Task InitAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        if (isReady)
            return;

        await Hardware.OpenAsync(cancellationToken).ConfigureAwait(false);
        await RestoreChoicesAsync(cancellationToken).ConfigureAwait(false);
        await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
        isReady = true;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        // A discovery test only stops the curves: the readings still show what its fan does.
        if (!IsAwake)
            return;

        await Hardware.UpdateAsync(ReadScope.All, cancellationToken).ConfigureAwait(false);

        foreach (var fan in Hardware.Fans)
        {
            await fan.Refresh(cancellationToken).ConfigureAwait(false);
        }

        foreach (var sensor in Hardware.TemperatureSensors)
        {
            await sensor.Refresh(cancellationToken).ConfigureAwait(false);
        }

        foreach (var control in Hardware.ThermalProfiles)
        {
            await control.Refresh(cancellationToken).ConfigureAwait(false);
        }

        foreach (var curve in fanCurves)
        {
            RecordTemperature(curve);

            // By index: a foreach over the IReadOnlyList allocates an enumerator, and this runs for every curve every tick.
            var fans = curve.Fans;
            for (var i = 0; i < fans.Count; i++)
            {
                History.Record(fans[i].Id, fans[i].CurrentSpeed);
            }
        }

        if (!MayDrive)
            return;

        CollectDueCurves(includeIdle: true);
        await ApplyDueCurvesAsync(refreshSensor: false, cancellationToken).ConfigureAwait(false);
    }

    public float?[] RecentReadings(string deviceId) => History.Recent(deviceId);

    /// <summary>Keeps what a curve's sensor read this tick; an asleep one read nothing.</summary>
    private void RecordTemperature(FanCurve curve) =>
        History.Record(curve.Sensor.Id, curve.Sensor.IsAsleep ? null : curve.Sensor.CurrentTemperature);

    public async Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        if (MayDrive)
            await ApplyCurvesUnderGateAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SuspendAsync(CancellationToken cancellationToken = default)
    {
        await powerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var inOrder = new Turn(powerGate);

        // A test must not drive its fan while the machine sleeps; a search must not load the CPU on the way down.
        using var turn = await TakeTurnAfterDiscoveryAsync(cancellationToken).ConfigureAwait(false);

        suspended = true;
        await ReleaseAllFansAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        await powerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var inOrder = new Turn(powerGate);
        using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);

        suspended = false;
        WakeRequested?.Invoke();
        if (!MayDrive)
            return;

        await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
        await ApplyCurvesUnderGateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Hands every fan back to its firmware, then saves. An app that never became ready has nothing to save.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnAfterDiscoveryAsync(cancellationToken).ConfigureAwait(false);

        var wasReady = isReady;
        isReady = false;
        SetIdentification(null);
        try
        {
            await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (wasReady)
                await StateStore.PersistAsync(CurrentState(), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Stops identifying a fan and the curves, and hands every fan back to its firmware.</summary>
    private async Task ReleaseAllFansAsync(CancellationToken cancellationToken)
    {
        SetIdentification(null);
        foreach (var curve in fanCurves)
        {
            curve.Reset();
        }

        await Hardware.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyCurvesUnderGateAsync(CancellationToken cancellationToken)
    {
        CollectDueCurves(includeIdle: false);
        if (dueCurves.Count > 0)
        {
            await Hardware.UpdateAsync(ReadScope.Only(dueDeviceIds), cancellationToken).ConfigureAwait(false);
            await RefreshDueFansAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await ApplyDueCurvesAsync(refreshSensor: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // After the curves ran, which is when their sensors were read. A failed curve still shows what it read.
            foreach (var plan in dueCurves)
            {
                RecordTemperature(plan.Curve);
            }
        }
    }

    /// <summary>Keeps the speeds of the due curves' fans that this tick read, in the history.</summary>
    private async Task RefreshDueFansAsync(CancellationToken cancellationToken)
    {
        foreach (var plan in dueCurves)
        {
            var fans = plan.Curve.Fans;
            for (var i = 0; i < fans.Count; i++) // by index, like RefreshAsync
            {
                var fan = fans[i];
                try
                {
                    // Hardware tells a duty only when this tick read it, and then it read the speed too. A fan it didn't read
                    // leaves its slot as it is: an earlier tick in the same slot may have read it.
                    if (fan.FanController is not DutyController duty ||
                        await duty.ReadBackAsync(cancellationToken).ConfigureAwait(false) is null)
                        continue;

                    await fan.Refresh(cancellationToken).ConfigureAwait(false);
                    History.Record(fan.Id, fan.CurrentSpeed);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Only shown to clients: a speed that can't be read is a gap, not a failed tick.
                    Logger.LogDebug(exception, "Couldn't read the speed of fan {FanId}.", fan.Id);
                }
            }
        }
    }

    /// <summary>
    /// Takes the curves due to probe now, once, so the curves a tick reads hardware for are the curves it applies. The
    /// devices to read are their sensors, and the controllers whose output a strategy wants to check. Not their fans'
    /// speeds, which no curve needs and which require a separate transaction on an embedded controller.
    /// </summary>
    /// <param name="includeIdle">
    /// Whether to take a curve that drives no fan too, or whose fans' firmware runs it, for clients to see its target.
    /// </param>
    private void CollectDueCurves(bool includeIdle)
    {
        dueCurves.Clear();
        dueDeviceIds.Clear();
        foreach (var plan in plans)
        {
            if (includeIdle ? plan.Curve.IsProbeDue : plan.IsDue)
            {
                dueCurves.Add(plan);
                dueDeviceIds.Add(plan.Curve.Sensor.Id);

                foreach (var strategy in plan.Strategies)
                {
                    if (strategy.NeedsReadBack)
                        dueDeviceIds.Add(strategy.Controller.Id);
                }
            }
        }
    }

    /// <summary>
    /// Applies each due curve on its own. A curve that fails, e.g. because its sensor stopped giving readings, hands
    /// its fans back to their firmware until it works again, and the other curves still run. So does one whose sensor is
    /// asleep, which is no failure. Also ends an identification that ran its time, and hands back the fans left behind.
    /// </summary>
    /// <exception cref="FanCurvesFailedException">
    /// Thrown after every curve ran, when any of them failed or a fan could not be handed back.
    /// </exception>
    private async Task ApplyDueCurvesAsync(bool refreshSensor, CancellationToken cancellationToken)
    {
        List<Exception>? failures = null;
        if (identification is { } running &&
            (running.Controller.IsReleaseOwed || Time.GetElapsedTime(running.Timestamp) >= IdentifyLimit))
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
                // Once, and to the firmware rather than the curve's lowest speed: a laptop's sleeping GPU shares its fans with
                // a CPU that may be hot.
                if (plan.IsActive)
                    await ReleaseAsync(plan, failures ??= [], cancellationToken).ConfigureAwait(false);

                continue;
            }

            try
            {
                await plan.ApplyAsync(cancellationToken, refreshSensor).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                TinyFanControlMetrics.CurveFailures.Add(1);
                (failures ??= []).Add(exception);
                plan.Curve.Reset(); // even if a release fails
                await ReleaseAsync(plan, failures, cancellationToken).ConfigureAwait(false);
            }
        }

        if (IsAnyFanLeftBehind())
        {
            try
            {
                await ReleaseLeftBehindAsync(Hardware.FanControllers, cancellationToken).ConfigureAwait(false);
            }
            catch (AggregateException exception)
            {
                (failures ??= []).AddRange(exception.InnerExceptions); // and the next tick tries again
            }
        }

        if (failures is { Count: > 0 })
            throw new FanCurvesFailedException(failures);
    }

    /// <summary>
    /// Hands every fan of <paramref name="plan"/> back to its firmware, as far as that works, and resets its curve once all
    /// are. <paramref name="failures"/> gets why some aren't.
    /// </summary>
    private static async Task ReleaseAsync(CurvePlan plan, List<Exception> failures, CancellationToken cancellationToken)
    {
        try
        {
            await FanController.ReleaseAllAsync(plan.Controllers, cancellationToken).ConfigureAwait(false);
            plan.Curve.Reset(); // last, so that a sleeping sensor's fans are released again after a failure
        }
        catch (AggregateException exception)
        {
            failures.AddRange(exception.InnerExceptions);
        }
    }

    /// <summary>
    /// Plans the curves again after a change, saves the change, then hands back to their firmware the controllers the
    /// new plan no longer drives: a deleted curve's fans, a fan the user set to Auto. Any other fan left behind is up to the
    /// ticks: the change has nothing to do with it, and must not seem to have failed.
    /// </summary>
    /// <param name="cancellationToken">Cancels saving and handing back.</param>
    /// <param name="asked">
    /// The controller of the fan the change is about, if it is about one. It is handed back even if an earlier change dropped
    /// it, so that a request made again doesn't report success while its fan still isn't with its firmware.
    /// </param>
    /// <exception cref="AggregateException">Thrown when some of those controllers could not be released.</exception>
    private async Task ReplanAsync(CancellationToken cancellationToken, FanController? asked = null)
    {
        var affected = plans.SelectMany(plan => plan.Controllers).Append(asked).OfType<FanController>().Distinct();
        plans = PlanCurves();
        WakeRequested?.Invoke();
        await PersistChangesAsync(cancellationToken).ConfigureAwait(false);

        await ReleaseLeftBehindAsync(affected, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Hands back those of <paramref name="controllers"/> that are left behind: the plan just dropped them, or an earlier
    /// attempt failed.
    /// </summary>
    /// <exception cref="AggregateException">Thrown when some of them could not be released. The ticks try again.</exception>
    private Task ReleaseLeftBehindAsync(IEnumerable<FanController> controllers, CancellationToken cancellationToken) =>
        FanController.ReleaseAllAsync(controllers.Where(IsLeftBehind), cancellationToken);

    private bool IsAnyFanLeftBehind()
    {
        // Every tick asks this, so no lambda: it would allocate.
        foreach (var controller in Hardware.FanControllers)
        {
            if (IsLeftBehind(controller))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the fan of <paramref name="controller"/> isn't with its firmware although neither a curve nor an
    /// identification drives it. Those two hand their own fans back, and try again when that fails.
    /// </summary>
    private bool IsLeftBehind(FanController controller)
    {
        if (controller is { IsAcquired: false, IsReleaseOwed: false } || controller == identification?.Controller)
            return false;

        foreach (var plan in plans)
        {
            foreach (var strategy in plan.Strategies)
            {
                if (strategy.Controller == controller)
                    return false;
            }
        }

        return true;
    }

    /// <summary>Restores the saved choices onto the devices the hardware has now, and plans the curves.</summary>
    private async Task RestoreChoicesAsync(CancellationToken cancellationToken)
    {
        var state = await StateStore.RehydrateAsync(Hardware.Fans, Hardware.TemperatureSensors, cancellationToken).ConfigureAwait(false);
        fanCurves = [.. state.FanCurves];
        autoFanIds = new HashSet<string>(state.AutoFanIds, StringComparer.OrdinalIgnoreCase);
        thermalProfileId = state.ThermalProfileId;
        plans = PlanCurves();
    }

    /// <summary>Plans the curves, without the fan being identified: nothing else may drive it meanwhile.</summary>
    private CurvePlan[] PlanCurves() => Planner.Plan(fanCurves, autoFanIds, identification?.Controller);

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
        SetIdentification(null);
    }

    private void SetIdentification(Identification? value)
    {
        if (identification == value)
            return;

        identification = value;
        plans = PlanCurves();
        WakeRequested?.Invoke();
    }

    /// <summary>Selects the thermal profile the user chose, if it is still there.</summary>
    private async Task SelectThermalProfileAsync(CancellationToken cancellationToken)
    {
        if (thermalProfileId is not null)
            await Hardware.SelectThermalProfileAsync(thermalProfileId, cancellationToken).ConfigureAwait(false);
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

    private TinyFanControlState CurrentState() => new(fanCurves, [.. autoFanIds], thermalProfileId);

    /// <summary>
    /// Saves right after a change. Saving only in <see cref="StopAsync"/> lost every edit made since start when the
    /// process crashed, was killed, or ran out of time during a Windows shutdown.
    /// </summary>
    /// <remarks>
    /// A save that still fails after the store's retries leaves the change in effect in memory;
    /// <see cref="StopAsync"/> saves it again.
    /// </remarks>
    private async Task PersistChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await StateStore.PersistAsync(CurrentState(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Logger.LogError(exception, "A change could not be saved. It is in effect, but is lost if the service doesn't stop normally.");
        }
    }

    public void Dispose()
    {
        // StopAsync waited for it; a test that still runs hands its fan back when it sees the cancel.
        Volatile.Read(ref discoveryRun)?.Cancel();
        Hardware.Dispose();
        gate.Dispose();
        powerGate.Dispose();
    }

    /// <param name="ByCheck">Whether the check of the headers runs it, rather than a client.</param>
    private sealed record Identification(string FanId, FanController Controller, long Timestamp, bool ByCheck = false);

    /// <summary>The right to run one operation, until it is disposed.</summary>
    private readonly struct Turn(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
