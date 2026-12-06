using FanControl.Core.Models;

namespace FanControl.App.Abstractions;

public interface IFanControlApp : IAsyncDisposable, IDisposable
{
        IReadOnlyCollection<FanDevice> Fans { get; }
        IReadOnlyCollection<FanController> FanControllers { get; }
        IReadOnlyCollection<FanCurve> FanCurves { get; }
        IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; }

        FanControlReadiness Readiness { get; }

        /// <summary>Creates a curve, or replaces the one with the same id. Its fans leave any other curve.</summary>
        Task<FanCurve> SaveFanCurveAsync(
                FanCurveDefinition definition,
                CancellationToken cancellationToken = default);

        Task AttachFanControllerAsync(
                string fanId,
                string controllerId,
                CancellationToken cancellationToken = default);

        /// <summary>Removes a curve. Its fans keep the last speed they were set to. Unknown ids are ignored.</summary>
        Task DeleteFanCurveAsync(
                Guid curveId,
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

        /// <summary>Hands every fan back to its firmware and saves the state.</summary>
        Task StopAsync(CancellationToken cancellationToken = default);
}

public enum FanControlReadiness
{
        NotInitialized = 0,
        Initializing = 1,
        Ready = 2,
        Stopped = 3,
        Failed = 4
}
