using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

/// <summary>
/// Finding a fan's controls, testing one and accepting it: the one workflow the CLI and the setup wizard both drive
/// through the service. Each client only shows <see cref="Discovery"/> its own way.
/// </summary>
/// <remarks>
/// A test owns the fans while it runs: <see cref="TestDiscoveryCandidateAsync"/> hands every fan back to its firmware and
/// sets <c>discoveryHoldsFans</c>, so <c>MayDrive</c> keeps the curves off them, and the run gives them back to the
/// curves when it ends, whether it passed, failed or was cancelled. Sleep and shutdown first cancel the run and wait
/// for it.
/// </remarks>
public sealed partial class TinyFanControlApp
{
    /// <summary>The search or test running in the background, if any. Set under the gate; it clears itself when it ends.</summary>
    private DiscoveryRun? discoveryRun;

    /// <summary>Replaced, never changed, under <see cref="discoveryLock"/>: clients read it outside the gate.</summary>
    private volatile DiscoveryStatus? discoveryStatus = discovery is null ? null : DiscoveryStatus.Initial;

    private readonly Lock discoveryLock = new();

    public DiscoveryStatus? Discovery => discoveryStatus;

    public async Task StartDiscoveryAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("looking for fan controls", cancellationToken).ConfigureAwait(false);

        var finder = RequireDiscovery();
        RequireDiscoveryIdle();
        SetDiscovery(DiscoveryStatus.Initial with { State = DiscoveryState.Discovering });
        WakeRequested?.Invoke();
        StartRun(async token =>
        {
            try
            {
                var report = await finder.DiscoverAsync(new ProgressSink(this), token).ConfigureAwait(false);
                return DiscoveryStatus.Initial with
                {
                    State = DiscoveryState.Ready,
                    Candidates = report.Candidates,
                    Notes = report.Notes,
                };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return DiscoveryStatus.Initial;
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Looking for the machine's fan controls failed.");
                return DiscoveryStatus.Initial with { State = DiscoveryState.Failed, Error = exception.Message };
            }
        });
    }

    public async Task TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("testing a fan control", cancellationToken).ConfigureAwait(false);

        var finder = RequireDiscovery();
        RequireDiscoveryIdle();
        CandidateOf(candidate);

        // Nothing else may drive a fan while the test does: its fan may be one a curve drives, through another backend.
        discoveryHoldsFans = true;
        try
        {
            await ReleaseAllFansAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            discoveryHoldsFans = false;
            if (exception is OperationCanceledException)
                throw;

            throw new InvalidOperationException("Not every fan could be handed back to its firmware, so nothing was tested.", exception);
        }

        var ready = discoveryStatus! with { Progress = null, LastTest = null, Error = null };
        SetDiscovery(ready with { State = DiscoveryState.Testing });
        WakeRequested?.Invoke();
        var referenceTemperature = ReferenceTemperature();
        StartRun(async token =>
        {
            try
            {
                var outcome = await finder.TestAsync(candidate, referenceTemperature, new ProgressSink(this), token).ConfigureAwait(false);
                return ready with
                {
                    LastTest = outcome,
                    Candidates = [.. ready.Candidates.Select(found => found.Index == candidate ? found with { TestPassed = outcome.Passed } : found)],
                };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return ready with { Error = "The test was cancelled." };
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Testing fan control candidate {Candidate} failed.", candidate);
                return ready with { Error = exception.Message };
            }
        });
    }

    public async Task AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken = default)
    {
        using var turn = await TakeTurnWhenReadyAsync("accepting a fan control", cancellationToken).ConfigureAwait(false);

        var finder = RequireDiscovery();
        RequireDiscoveryIdle();
        CandidateOf(candidate);
        await EndIdentificationAsync(cancellationToken).ConfigureAwait(false);

        // Saved first, so that the curves come back onto the devices the backend has once it is open again.
        await StateStore.PersistAsync(CurrentState(), cancellationToken).ConfigureAwait(false);
        var backendId = finder.Accept(candidate);

        // Accepted: what follows finishes, whatever the client does.
        Exception? reopenFailure = null;
        try
        {
            await Hardware.ReopenAsync(backendId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            reopenFailure = exception;
        }

        await RestoreChoicesAsync(CancellationToken.None).ConfigureAwait(false);
        UpdateDiscovery(status => status with { AcceptedCandidate = reopenFailure is null ? candidate : null, Error = null });

        if (reopenFailure is not null)
        {
            Logger.LogError(reopenFailure, "Hardware backend {Backend} could not be opened again after a fan control was accepted.", backendId);
            throw new InvalidOperationException(
                $"The fan profile was saved. TinyFanControl couldn't activate it. Try restarting the service. {reopenFailure.Message}",
                reopenFailure);
        }
    }

    public Task CancelDiscoveryAsync(CancellationToken cancellationToken = default) =>
        CancelRunAsync(headerCheck: false, cancellationToken);

    /// <summary>
    /// Cancels the background run and waits for it, if it is a check of the headers when <paramref name="headerCheck"/>
    /// is set, or a search or a test when it isn't: each has its own cancel.
    /// </summary>
    private async Task CancelRunAsync(bool headerCheck, CancellationToken cancellationToken)
    {
        if (IsHeaderCheckRunning() != headerCheck)
            return;

        // A running one works without the gate: cancel it straight away.
        var run = Volatile.Read(ref discoveryRun);
        if (run is null)
        {
            // It may still be starting under the gate, before its run has been published.
            using var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);
            run = discoveryRun;
        }

        if (run is not null && IsHeaderCheckRunning() == headerCheck)
            await run.CancelAndWaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool IsHeaderCheckRunning() => headerCheckStatus.State is HeaderCheckState.Checking;

    /// <summary>Stops discovery and takes the gate with no run left that could drive a fan during sleep or shutdown.</summary>
    private async ValueTask<Turn> TakeTurnAfterDiscoveryAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            // The worker needs the gate to finish. Check again in case a new run started while we waited.
            if (Volatile.Read(ref discoveryRun) is { } run)
                await run.CancelAndWaitAsync(cancellationToken).ConfigureAwait(false);

            var turn = await TakeTurnAsync(cancellationToken).ConfigureAwait(false);
            if (discoveryRun is null)
                return turn;

            turn.Dispose();
        }
    }

    /// <summary>Gets the discovery, or tells why there is none.</summary>
    private IFanDiscovery RequireDiscovery() =>
        discovery ?? throw new InvalidOperationException("This service can't look for fan controls on this machine.");

    private void RequireDiscoveryIdle()
    {
        if (discoveryRun is not null)
            throw new InvalidOperationException(IsHeaderCheckRunning()
                ? "The fan headers are being checked; wait for the check to end, or cancel it."
                : "A search or a test of fan controls is running; wait for it to end, or cancel it.");
        if (suspended)
            throw new InvalidOperationException("The machine is going to sleep.");
    }

    /// <summary>Gets a candidate the last search found.</summary>
    private DiscoveryCandidate CandidateOf(int index)
    {
        var status = discoveryStatus!;
        if (status.State is not DiscoveryState.Ready)
            throw new InvalidOperationException("No fan controls were found yet: look for them first.");

        return status.Candidates.FirstOrDefault(candidate => candidate.Index == index)
            ?? throw new ArgumentOutOfRangeException(nameof(index), index, "The last search found no such candidate.");
    }

    /// <summary>Runs a search or a test in the background. Called under the gate, while none runs.</summary>
    private void StartRun(Func<CancellationToken, Task<DiscoveryStatus>> work) => StartBackground(async token =>
    {
        var result = await work(token).ConfigureAwait(false);
        return () => SetDiscovery(result);
    });

    /// <summary>
    /// Runs a search, a test or a check of the fan headers in the background: one at a time, and each is stopped and
    /// waited for before the machine sleeps or the service stops. Called under the gate, while none runs.
    /// </summary>
    /// <param name="work">Does the work, and gives what tells clients how it went, which runs under the gate once it is over.</param>
    private void StartBackground(Func<CancellationToken, Task<Action>> work)
    {
        var run = new DiscoveryRun();
        Volatile.Write(ref discoveryRun, run);
        _ = Task.Run(async () =>
        {
            try
            {
                var publish = await work(run.Token).ConfigureAwait(false);
                using var turn = await TakeTurnAsync(CancellationToken.None).ConfigureAwait(false);
                if (discoveryHoldsFans)
                    await GiveFansBackToCurvesAsync().ConfigureAwait(false);

                // Once clients see it ended, the next request must be able to use the result immediately.
                Volatile.Write(ref discoveryRun, null);
                publish();
            }
            catch (Exception exception)
            {
                Interlocked.CompareExchange(ref discoveryRun, null, run);
                Logger.LogError(exception, "A search, a test of fan controls or a check of the fan headers ended unexpectedly.");
            }
            finally
            {
                run.End();
            }
        });
    }

    /// <summary>Lets the curves drive the fans again once a test ended.</summary>
    private async Task GiveFansBackToCurvesAsync()
    {
        try
        {
            discoveryHoldsFans = false;
            if (MayDrive)
                await ApplyCurvesUnderGateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "The curves could not take the fans back after a test; the next tick tries again.");
        }
    }

    /// <summary>
    /// Restores the saved choices onto the devices the hardware has now, after a backend was opened again, and hands
    /// back the controllers the new plan no longer drives.
    /// </summary>
    private async Task RestoreChoicesAsync(CancellationToken cancellationToken)
    {
        var state = await StateStore.RehydrateAsync(Hardware.Fans, Hardware.TemperatureSensors, cancellationToken).ConfigureAwait(false);
        var previous = plans;
        fanCurves = [.. state.FanCurves];
        autoFanIds = new HashSet<string>(state.AutoFanIds, StringComparer.OrdinalIgnoreCase);
        thermalProfileId = state.ThermalProfileId;
        plans = PlanCurves();

        var driven = plans.SelectMany(plan => plan.Controllers).ToHashSet();
        var dropped = previous
            .SelectMany(plan => plan.Controllers)
            .Where(controller => controller.IsAcquired && !driven.Contains(controller))
            .Distinct()
            .ToArray();

        try
        {
            await FanController.ReleaseAllAsync(dropped, cancellationToken).ConfigureAwait(false);
        }
        catch (AggregateException exception)
        {
            Logger.LogError(exception, "Some fans the curves no longer drive could not be handed back to their firmware.");
        }

        if (MayDrive)
            await SelectThermalProfileAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the hottest CPU temperature for discovery, which watches the fan follow it. The sensors are picked once,
    /// for the whole test: none is replaced while it runs. It reads what the last refresh read, without the gate: the
    /// service refreshes every sensor while discovery runs.
    /// </summary>
    private Func<CancellationToken, ValueTask<float?>> ReferenceTemperature()
    {
        var sensors = TemperatureSensors.Where(sensor => sensor.HardwareKind is HardwareKind.Cpu).ToArray();
        return _ => ValueTask.FromResult(IsAwake ? Hottest(sensors) : null);
    }

    private static float? Hottest(TemperatureSensor[] sensors)
    {
        float? hottest = null;
        foreach (var sensor in sensors)
        {
            if (sensor.CurrentTemperature is { } temperature && (hottest is null || temperature > hottest))
                hottest = temperature;
        }

        return hottest;
    }

    private void SetDiscovery(DiscoveryStatus status) => UpdateDiscovery(_ => status);

    private void UpdateDiscovery(Func<DiscoveryStatus, DiscoveryStatus> change)
    {
        lock (discoveryLock)
        {
            discoveryStatus = change(discoveryStatus!);
        }
    }

    /// <summary>A search or a test running in the background.</summary>
    /// <remarks>Its token source is never disposed: <see cref="Cancel"/> may come at any time, and it owns no timer.</remarks>
    private sealed class DiscoveryRun
    {
        private readonly CancellationTokenSource cancel = new();
        private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken Token => cancel.Token;

        public void Cancel() => cancel.Cancel();

        /// <summary>Waits for the run to end, its fan handed back and the curves told.</summary>
        public async Task CancelAndWaitAsync(CancellationToken cancellationToken)
        {
            Cancel();
            await ended.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public void End() => ended.TrySetResult();
    }

    /// <summary>Puts what a search or a test reports into the status at once, unlike <see cref="Progress{T}"/>, which posts it.</summary>
    private sealed class ProgressSink(TinyFanControlApp app) : IProgress<DiscoveryProgress>
    {
        public void Report(DiscoveryProgress value) => app.UpdateDiscovery(status =>
            status.State is DiscoveryState.Discovering or DiscoveryState.Testing ? status with { Progress = value } : status);
    }
}
