using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

/// <summary>
/// The TinyFanControl application: the hardware, what the user asked of it, and the tick that carries it out.
/// </summary>
/// <remarks>
/// The operations are safe to call concurrently, e.g. a client's request during a tick: they take turns. The
/// collections are safe to read at any time.
/// </remarks>
public interface ITinyFanControlApp : IDisposable
{
        IReadOnlyCollection<FanDevice> Fans { get; }
        IReadOnlyCollection<FanCurve> FanCurves { get; }
        IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; }
        IReadOnlyCollection<ThermalProfileControl> ThermalProfiles { get; }

        /// <summary>Gets every registered hardware backend and how it is doing.</summary>
        IReadOnlyCollection<BackendStatus> Backends { get; }

        /// <summary>Gets whether the app drives the fan with <paramref name="fanId"/> or leaves it to its firmware.</summary>
        FanMode GetFanMode(string fanId);

        /// <summary>Creates a curve, or replaces the one with the same id. Its fans leave any other curve.</summary>
        Task<FanCurve> SaveFanCurveAsync(
                FanCurveDefinition definition,
                CancellationToken cancellationToken = default);

        /// <summary>Removes a curve. Its fans go back to their firmware. Unknown ids are ignored.</summary>
        Task DeleteFanCurveAsync(
                Guid curveId,
                CancellationToken cancellationToken = default);

        /// <summary>
        /// Leaves a fan to its firmware (<see cref="FanMode.Auto"/>), at once, or lets its curve drive it again
        /// (<see cref="FanMode.Curve"/>), from the next tick.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the fan is unknown or nothing can drive it.</exception>
        Task SetFanModeAsync(
                string fanId,
                FanMode mode,
                CancellationToken cancellationToken = default);

        /// <summary>Switches the firmware to a thermal profile, and selects it again after every start and resume.</summary>
        /// <exception cref="InvalidOperationException">Thrown when no thermal profile has <paramref name="profileId"/>.</exception>
        Task SetThermalProfileAsync(
                string profileId,
                CancellationToken cancellationToken = default);

        /// <summary>Gets the fan being identified, or <see langword="null"/>.</summary>
        string? IdentifiedFanId { get; }

        /// <summary>
        /// Runs one fan at full speed, so that someone can tell which fan it is, then hands it back to its firmware or its
        /// curve. It ends by itself after a minute, when another fan is identified, and when the machine sleeps.
        /// </summary>
        /// <param name="fanId">The fan, or <see langword="null"/> to end it now.</param>
        /// <param name="cancellationToken">A token used to cancel the operation.</param>
        /// <exception cref="InvalidOperationException">Thrown when the fan is unknown or nothing can drive it.</exception>
        Task IdentifyFanAsync(
                string? fanId,
                CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets what finding the machine's fan controls is doing, or <see langword="null"/> when this app can't look for
        /// them.
        /// </summary>
        DiscoveryStatus? Discovery { get; }

        /// <summary>
        /// Starts looking for the machine's fan controls, in the background: <see cref="Discovery"/> tells how it goes. It
        /// only reads, and puts the CPU to work for about a minute. Forgets what an earlier search found.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown when this app can't look for fan controls, a search or a test is running, or the machine is going to sleep.
        /// </exception>
        Task StartDiscoveryAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Pauses curves and starts a background test of a candidate's control. The test requests full speed, then
        /// each level, with a one-minute limit. Its outcome reports whether firmware control was restored.
        /// </summary>
        /// <param name="candidate">The candidate's index, as <see cref="Discovery"/> lists it.</param>
        /// <param name="cancellationToken">A token used to cancel the request; <see cref="CancelDiscoveryAsync"/> stops the test.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when there is no such candidate.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when nothing was found yet, the candidate has nothing to test, a search or a test is running, or the
        /// machine is going to sleep.
        /// </exception>
        Task TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken = default);

        /// <summary>
        /// Saves a candidate, a control only once its test passed, and opens its backend again so that the fan it found
        /// appears and the curves that name it drive it.
        /// </summary>
        /// <param name="candidate">The candidate's index, as <see cref="Discovery"/> lists it.</param>
        /// <param name="cancellationToken">A token used to cancel the operation.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when there is no such candidate.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when nothing was found yet, the candidate's control hasn't passed a test, or a search or a test is running.
        /// </exception>
        Task AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken = default);

        /// <summary>
        /// Stops a search or test and waits for cleanup, including any attempt to restore firmware control.
        /// </summary>
        Task CancelDiscoveryAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Describes the hardware, for someone to diagnose a problem with. Reads every chip again, which can take seconds
        /// and holds up the next tick meanwhile.
        /// </summary>
        Task<string> DescribeHardwareAsync(CancellationToken cancellationToken = default);

        Task InitAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets what the ticks read from a curve's sensor or fan over the last 30 s (°C or RPM), oldest first, one a
        /// <see cref="ReadingHistory.SlotMs"/> and null where nothing was read; empty for a device no curve reads. Fans
        /// have gaps where <see cref="ApplyCurvesAsync"/> ran, which rarely reads their speeds.
        /// </summary>
        float?[] RecentReadings(string deviceId);

        /// <summary>Refreshes every fan and sensor reading and applies the curves.</summary>
        /// <exception cref="FanCurvesFailedException">Thrown when a curve failed; its fans were released and the others ran.</exception>
        Task RefreshAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies the curves only, which reads just the sensors they are bound to, and a fan only when its output is due
        /// a check. For ticks when nobody is looking at the other readings.
        /// </summary>
        /// <exception cref="FanCurvesFailedException">Thrown when a curve failed; its fans were released and the others ran.</exception>
        Task ApplyCurvesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Hands every fan back to its firmware before the machine sleeps, and stops driving them until
        /// <see cref="ResumeAsync"/>. Firmware often resets on resume, so nothing driven may outlive the sleep.
        /// </summary>
        Task SuspendAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Selects the thermal profile again and takes the fans back: the curves apply at once, uploading firmware
        /// tables anew.
        /// </summary>
        /// <exception cref="FanCurvesFailedException">Thrown when a curve failed; its fans were released and the others ran.</exception>
        Task ResumeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// How long until the next unwatched tick is due, or <see langword="null"/> to use the daemon's default interval
        /// (e.g. while an active curve probes at that pace, is overdue, or a fan is being identified).
        /// <see cref="Timeout.InfiniteTimeSpan"/> means nothing needs ticking until <see cref="WakeRequested"/>.
        /// </summary>
        TimeSpan? NextUnwatchedTickDelay => null;

        /// <summary>Raised when state changed so an idle daemon should wake and re-evaluate its tick schedule.</summary>
        event Action? WakeRequested
        {
                add { }
                remove { }
        }

        /// <summary>Hands every fan back to its firmware and saves the state.</summary>
        Task StopAsync(CancellationToken cancellationToken = default);
}
