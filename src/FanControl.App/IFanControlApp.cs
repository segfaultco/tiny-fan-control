using FanControl.App.Hardware;
using FanControl.Core.Models;

namespace FanControl.App;

/// <summary>
/// The fan control application: the hardware, what the user asked of it, and the tick that carries it out.
/// </summary>
/// <remarks>
/// The operations are safe to call concurrently, e.g. a client's request during a tick: they take turns. The
/// collections are safe to read at any time.
/// </remarks>
public interface IFanControlApp : IDisposable
{
        IReadOnlyCollection<FanDevice> Fans { get; }
        IReadOnlyCollection<FanController> FanControllers { get; }
        IReadOnlyCollection<FanCurve> FanCurves { get; }
        IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; }
        IReadOnlyCollection<ThermalProfileControl> ThermalProfiles { get; }

        /// <summary>Gets every registered hardware backend and what its probe found.</summary>
        IReadOnlyCollection<BackendStatus> Backends { get; }

        /// <summary>Gets whether the app drives the fan with <paramref name="fanId"/> or leaves it to its firmware.</summary>
        FanMode GetFanMode(string fanId);

        /// <summary>Creates a curve, or replaces the one with the same id. Its fans leave any other curve.</summary>
        Task<FanCurve> SaveFanCurveAsync(
                FanCurveDefinition definition,
                CancellationToken cancellationToken = default);

        /// <summary>Makes a controller drive a fan. The controller the fan had before goes back to its firmware.</summary>
        Task AttachFanControllerAsync(
                string fanId,
                string controllerId,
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

        Task InitAsync(CancellationToken cancellationToken = default);
        /// <summary>Refreshes every fan and sensor reading and applies the curves.</summary>
        /// <exception cref="FanCurvesFailedException">Thrown when a curve failed; its fans were released and the others ran.</exception>
        Task RefreshAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies the curves only, which reads just the sensors they are bound to. For ticks when nobody is
        /// looking at the other readings.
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

        /// <summary>Hands every fan back to its firmware and saves the state.</summary>
        Task StopAsync(CancellationToken cancellationToken = default);
}
