using System.Text;
using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Hardware;

/// <summary>
/// A registered backend and its session, behind the one place that catches its failures, so that none of them stops
/// the other backends.
/// </summary>
/// <remarks>
/// While a backend fails, its devices give no readings: the curves that follow them hand their fans back rather than
/// trust an old temperature. The next read that works ends the failure. A backend that fails to open stays closed.
/// </remarks>
internal sealed class GuardedBackend(IHardwareBackend backend, ILogger logger) : IDisposable
{
    private BackendProbe? probe;

    /// <summary>How opening or the last read failed, or <see langword="null"/> when it worked.</summary>
    private BackendProbe? failure;

    /// <summary>Cached status object, replaced only when <see cref="probe"/> or <see cref="failure"/> changes.</summary>
    private BackendStatus? status;

    /// <summary>Whether the fans a crashed run may have driven were handed back.</summary>
    private bool leftoversReleased;

    /// <summary>Gets the backend's id.</summary>
    public string Id => backend.Id;

    /// <summary>Gets the open session, or <see langword="null"/> when the machine lacks the hardware or it failed to open.</summary>
    public IHardwareSession? Session { get; private set; }

    /// <summary>Gets how the backend is doing, or <see langword="null"/> until it was probed.</summary>
    public BackendStatus? Status => status;

    /// <summary>Opens the backend if its probe finds its hardware, then releases its fans.</summary>
    public async ValueTask OpenAsync(CancellationToken cancellationToken) =>
        SetFailure(await CatchAsync(this, static (self, token) => self.OpenSessionAsync(token), cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Hands the session's fans back to their firmware, closes it, and opens the backend again as if for the first time:
    /// after what it opens with changed, such as a profile the user accepted.
    /// </summary>
    /// <exception cref="AggregateException">Thrown when a fan could not be handed back; the session stays open.</exception>
    public async ValueTask ReopenAsync(CancellationToken cancellationToken)
    {
        if (Session is { } session)
            await FanController.ReleaseAllAsync(session.FanControllers, cancellationToken).ConfigureAwait(false);

        Dispose();
        probe = null;
        failure = null;
        status = null;
        leftoversReleased = false;
        await OpenAsync(cancellationToken).ConfigureAwait(false);
        if (Session is null || failure is not null)
            throw new InvalidOperationException($"Could not reopen '{Id}'. {Status?.Probe.Reason}");
    }

    /// <summary>Reads the hardware behind the devices in <paramref name="scope"/>.</summary>
    public async ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        if (Session is not { } session)
            return;

        SetFailure(await CatchAsync(
            (Self: this, session, scope),
            static (args, token) => args.Self.ReadAsync(args.session, args.scope, token),
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Selects a thermal profile, if it is one of this backend's. A firmware that refuses can still be read.</summary>
    public async ValueTask SelectThermalProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        if (Session?.ThermalProfiles.FirstOrDefault(control => control.Contains(profileId)) is not { } control)
            return;

        var exception = await CatchAsync(
            (control, profileId),
            static (args, token) => new ValueTask(args.control.SelectAsync(args.profileId, token)),
            cancellationToken).ConfigureAwait(false);
        if (exception is not null)
            logger.LogError(exception, "Hardware backend {Backend} could not select thermal profile {Profile}.", backend.Id, profileId);
    }

    /// <summary>Describes the backend, its controllers, and what its session says about the hardware, or how that failed.</summary>
    public string Describe()
    {
        var text = new StringBuilder($"== {backend.Id}: {Status?.Probe.Result}. {Status?.Probe.Reason}\n");
        if (Session is not { } session)
            return text.ToString();

        // Clients only see the controllers that were paired with a fan.
        foreach (var controller in session.FanControllers)
        {
            var fan = session.Fans.FirstOrDefault(candidate => candidate.FanController == controller);
            text.Append($"{controller.GetType().Name} {controller.Id}: {(controller.IsAcquired ? "driven" : "released")}, fan {fan?.Id ?? "none"}\n");
        }

        try
        {
            text.Append(session.Describe());
        }
        catch (Exception exception)
        {
            text.Append(exception);
        }

        return text.ToString();
    }

    public void Dispose()
    {
        Session?.Dispose();
        Session = null;
    }

    /// <summary>Runs an operation on the hardware and gets what it threw, if anything.</summary>
    /// <remarks>The operation takes its arguments from <paramref name="arguments"/>, so that a tick allocates no closure.</remarks>
    private static async ValueTask<Exception?> CatchAsync<T>(T arguments, Func<T, CancellationToken, ValueTask> operation, CancellationToken cancellationToken)
    {
        try
        {
            await operation(arguments, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return exception;
        }
    }

    private async ValueTask OpenSessionAsync(CancellationToken cancellationToken)
    {
        probe = backend.Probe();
        UpdateStatus();
        if (probe.Result is not ProbeResult.Supported)
            return;

        Session = await backend.OpenAsync(cancellationToken).ConfigureAwait(false);

        foreach (var fan in Session.Fans)
            fan.RefreshHandler = UnlessFailing(fan.RefreshHandler);

        foreach (var sensor in Session.TemperatureSensors)
            sensor.RefreshHandler = UnlessFailing(sensor.RefreshHandler);

        foreach (var control in Session.ThermalProfiles)
            control.RefreshHandler = UnlessFailing(control.RefreshHandler);

        foreach (var duty in Session.FanControllers.OfType<DutyController>())
            duty.ReadBackHandler = UnlessFailing(duty.ReadBackHandler);

        await ReleaseLeftoversAsync(Session, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes a device's refresh give no reading while the backend fails, rather than the last one it read.</summary>
    private Func<CancellationToken, ValueTask<T>>? UnlessFailing<T>(Func<CancellationToken, ValueTask<T>>? refresh) => refresh is null
        ? null
        : token => failure is null ? refresh(token) : ValueTask.FromResult(default(T)!);

    private async ValueTask ReadAsync(IHardwareSession session, ReadScope scope, CancellationToken cancellationToken)
    {
        await ReleaseLeftoversAsync(session, cancellationToken).ConfigureAwait(false);
        await session.UpdateAsync(scope, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases the fans, once: a run that crashed may have left one at a fixed speed. A release that fails is tried
    /// again before every read.
    /// </summary>
    private async ValueTask ReleaseLeftoversAsync(IHardwareSession session, CancellationToken cancellationToken)
    {
        if (leftoversReleased)
            return;

        var leftovers = session.FanControllers.Where(controller => !controller.IsAcquired);
        await FanController.ReleaseAllAsync(leftovers, cancellationToken).ConfigureAwait(false);
        leftoversReleased = true;
    }

    /// <summary>Remembers whether the hardware answers, and logs it when that changes.</summary>
    private void SetFailure(Exception? exception)
    {
        var wasFailing = failure is not null;
        var nextFailure = exception is null ? null : BackendProbe.Failed(exception.Message);
        if (failure != nextFailure)
        {
            failure = nextFailure;
            UpdateStatus();
        }

        if (exception is not null && !wasFailing)
            logger.LogError(exception, "Hardware backend {Backend} failed; the others go on without it.", backend.Id);
        else if (exception is null && wasFailing)
            logger.LogInformation("Hardware backend {Backend} works again.", backend.Id);
    }

    private void UpdateStatus() => status = (failure ?? probe) is { } state ? new(backend.Id, state) : null;
}
