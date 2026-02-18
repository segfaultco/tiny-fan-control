using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Core.Models;

namespace FanControl.App.Abstractions;

public interface IFanControlApp : IAsyncDisposable, IDisposable
{
    IReadOnlyCollection<FanDevice> Fans { get; }
    IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; }

    Task StartAsync(CancellationToken cancellationToken = default);
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
