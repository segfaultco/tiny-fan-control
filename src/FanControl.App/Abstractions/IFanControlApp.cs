using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Core.Models;

namespace FanControl.App.Abstractions;

public interface IFanControlApp : IAsyncDisposable, IDisposable
{
    Task<IReadOnlyCollection<FanDevice>> RetrieveFansAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<FanController>> RetrieveFanControllersAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<FanCurve>> RetrieveFanCurvesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyCollection<TemperatureSensor>> RetrieveTemperatureSensorsAsync(CancellationToken cancellationToken = default);

    Task<FanCurve> AttachFanCurve(
        string fanId,
        string sensorId,
        IEnumerable<(float TemperatureC, int Percentage)> points,
        float temperatureHysteresisC = 0f,
        CancellationToken cancellationToken = default);

    Task PersistConfiguration(CancellationToken cancellationToken = default);

    Task StartAsync(CancellationToken cancellationToken = default);
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
