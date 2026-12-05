using FanControl.Core.Models;

namespace FanControl.App.Abstractions;

public interface IFanControlApp : IAsyncDisposable, IDisposable
{
        IReadOnlyCollection<FanDevice> Fans { get; }
        IReadOnlyCollection<FanController> FanControllers { get; }
        IReadOnlyCollection<FanCurve> FanCurves { get; }
        IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; }

        FanControlReadiness Readiness { get; }

        Task<FanCurve> AttachFanCurveAsync(
                string fanId,
                string sensorId,
                IEnumerable<(float TemperatureC, int Percentage)> points,
                float temperatureHysteresisC = 0f,
                int probeIntervalMs = FanCurve.DefaultProbeIntervalMs,
                CancellationToken cancellationToken = default);

        Task AttachFanControllerAsync(
                string fanId,
                string controllerId,
                CancellationToken cancellationToken = default);

        Task DetachFanCurveAsync(
                string fanId,
                CancellationToken cancellationToken = default);

        Task InitAsync(CancellationToken cancellationToken = default);
        /// <summary>Refreshes every fan and sensor reading and applies the curves.</summary>
        Task RefreshAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies the curves only, which reads just the sensors they are bound to. For ticks when nobody is
        /// looking at the other readings.
        /// </summary>
        Task ApplyCurvesAsync(CancellationToken cancellationToken = default);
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
