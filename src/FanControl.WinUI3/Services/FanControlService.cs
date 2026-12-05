using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>
/// UI-agnostic state shared by the main window and the tray flyout. Talks to the daemon over IPC
/// and falls back to sample data when the daemon is unreachable.
/// </summary>
/// <remarks>
/// <see cref="Changed"/> can be raised from any thread; subscribers marshal to their dispatcher.
/// Curve edits stay local (pending) until applied or detached, so periodic refreshes don't overwrite them.
/// </remarks>
public sealed class FanControlService
{
    public static FanControlService Instance { get; } = new();

    private const int SnapshotTimeoutMs = 2000;
    private const int PollIntervalMs = 5000;
    private const float DefaultHysteresisC = 2f;
    private const int DefaultProbeIntervalMs = 1000;

    private readonly object _gate = new();
    private readonly MessageDispatcher _dispatcher = new();
    private readonly HashSet<string> _pendingEdits = new(StringComparer.Ordinal);
    private ControlState _state = ControlState.Checking;
    private int _refreshSequence;
    private int _pollingLeases;
    private CancellationTokenSource? _pollingCancellation;

    public event Action? Changed;

    public ControlState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>
    /// Keeps the state refreshed while the returned lease is alive. Polling stops when the last lease is disposed,
    /// so a tray-only app does no IPC work.
    /// </summary>
    public IDisposable BeginPolling()
    {
        lock (_gate)
        {
            if (_pollingLeases++ == 0)
            {
                _pollingCancellation = new CancellationTokenSource();
                _ = PollAsync(_pollingCancellation.Token);
            }
        }

        return new PollingLease(this);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var sequence = Interlocked.Increment(ref _refreshSequence);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(SnapshotTimeoutMs));

            var snapshot = await _dispatcher
                .RequestSnapshotAsync(timeout.Token)
                .ConfigureAwait(false);

            if (Volatile.Read(ref _refreshSequence) != sequence) return;
            PublishSnapshot(snapshot);
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _refreshSequence) != sequence) return;
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested) return;
            PublishOffline(Describe(ex));
        }
    }

    public void SetCurveSensor(string fanId, string sensorId)
    {
        MutateFan(fanId, fan => fan with { Curve = fan.Curve with { SensorId = sensorId } });
    }

    public void SetCurvePoint(string fanId, int index, double temperatureC, int percentage)
    {
        MutateFan(fanId, fan =>
        {
            var points = fan.Curve.Points.ToArray();
            if (index < 0 || index >= points.Length) return fan;

            var (min, max) = TemperatureBounds(points, index);
            var clamped = Math.Clamp(Math.Round(temperatureC), min, max);
            points[index] = points[index] with
            {
                TemperatureC = clamped,
                Percentage = Math.Clamp(percentage, 0, 100),
            };
            return fan with { Curve = fan.Curve with { Points = points } };
        });
    }

    public void AddCurvePoint(string fanId)
    {
        MutateFan(fanId, fan =>
        {
            var points = fan.Curve.Points.ToArray();
            if (points.Length == 0)
            {
                return fan with { Curve = fan.Curve with { Points = [new CurvePoint(50, 50)] } };
            }

            var last = points[^1];
            double temperature;
            if (last.TemperatureC + 10 <= 100)
            {
                temperature = last.TemperatureC + 10;
            }
            else if (points.Length >= 2)
            {
                temperature = (points[^2].TemperatureC + last.TemperatureC) / 2;
                if (temperature - points[^2].TemperatureC < 1 || last.TemperatureC - temperature < 1) return fan;
            }
            else
            {
                temperature = Math.Max(0, last.TemperatureC - 10);
            }

            return fan with
            {
                Curve = fan.Curve with { Points = [.. points, new CurvePoint(temperature, 50)] },
            };
        });
    }

    public void RemoveCurvePoint(string fanId, int index)
    {
        MutateFan(fanId, fan =>
        {
            var points = fan.Curve.Points.ToArray();
            if (points.Length <= 1 || index < 0 || index >= points.Length) return fan;
            return fan with { Curve = fan.Curve with { Points = points.Where((_, i) => i != index).ToArray() } };
        });
    }

    public async Task ApplyCurveAsync(string fanId, CancellationToken cancellationToken = default)
    {
        var fan = FindFan(fanId);
        if (fan is null) return;

        try
        {
            if (State.Source == DataSourceKind.Daemon)
            {
                var points = fan.Curve.Points
                    .Select(p => new AttachFanCurveMessage.CurvePointDto((float)p.TemperatureC, p.Percentage))
                    .ToArray();

                var snapshot = await _dispatcher.AttachFanCurveAsync(
                    fanId,
                    fan.Curve.SensorId,
                    points,
                    fan.Curve.TemperatureHysteresisC,
                    fan.Curve.ProbeIntervalMs,
                    cancellationToken).ConfigureAwait(false);

                ClearPendingEdit(fanId);
                PublishSnapshot(snapshot);
            }
            else
            {
                ClearPendingEdit(fanId);
                MutateFan(fanId, f => f with
                {
                    Curve = f.Curve with
                    {
                        LastAppliedPercentage = Interpolate(f.Curve.Points, SensorTemperature(f.Curve.SensorId)),
                    },
                    Attached = true,
                }, markPending: false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            PublishDetail($"Apply failed: {Describe(ex)}");
        }
    }

    public async Task DetachCurveAsync(string fanId, CancellationToken cancellationToken = default)
    {
        try
        {
            if (State.Source == DataSourceKind.Daemon)
            {
                var snapshot = await _dispatcher
                    .DetachFanCurveAsync(fanId, cancellationToken)
                    .ConfigureAwait(false);
                ClearPendingEdit(fanId);
                PublishSnapshot(snapshot);
            }
            else
            {
                ClearPendingEdit(fanId);
                MutateFan(
                    fanId,
                    f => f with { Attached = false, Curve = f.Curve with { LastAppliedPercentage = null } },
                    markPending: false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            PublishDetail($"Detach failed: {Describe(ex)}");
        }
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void EndPolling()
    {
        CancellationTokenSource? cancellation = null;
        lock (_gate)
        {
            if (_pollingLeases > 0 && --_pollingLeases == 0)
            {
                cancellation = _pollingCancellation;
                _pollingCancellation = null;
            }
        }

        cancellation?.Cancel();
    }

    private void PublishSnapshot(CurrentSnapshotMessage snapshot)
    {
        lock (_gate)
        {
            _state = KeepPendingEdits(FromSnapshot(snapshot));
        }

        Changed?.Invoke();
    }

    private void PublishOffline(string detail)
    {
        lock (_gate)
        {
            // Keep the sample data (and any edits made to it) once we are already offline.
            _state = _state.Source == DataSourceKind.Mock
                ? _state with { Detail = detail }
                : MockState(detail);
        }

        Changed?.Invoke();
    }

    private void PublishDetail(string detail)
    {
        lock (_gate) _state = _state with { Detail = detail };
        Changed?.Invoke();
    }

    /// <summary>Must be called under <see cref="_gate"/>.</summary>
    private ControlState KeepPendingEdits(ControlState next)
    {
        if (_pendingEdits.Count == 0) return next;

        var fans = next.Fans.Select(fan =>
        {
            if (!_pendingEdits.Contains(fan.Id)) return fan;
            var local = _state.Fans.FirstOrDefault(f => f.Id == fan.Id);
            return local is null ? fan : fan with { Curve = local.Curve };
        }).ToArray();

        return next with { Fans = fans };
    }

    private static ControlState FromSnapshot(CurrentSnapshotMessage snapshot)
    {
        var sensors = snapshot.Sensors
            .Select(s => new SensorInfo(s.Id, s.Name, s.CurrentTemperature))
            .ToArray();

        var curvesByFan = snapshot.FanCurves
            .GroupBy(c => c.FanId)
            .ToDictionary(g => g.Key, g => g.First());

        var fans = snapshot.Fans.Select(f =>
        {
            var curveDto = curvesByFan.GetValueOrDefault(f.Id);
            var curve = curveDto is null ? DefaultCurve(sensors) : new FanCurve(
                curveDto.SensorId,
                curveDto.Points.Select(p => new CurvePoint((double)p.TemperatureC, p.Percentage)).ToArray(),
                curveDto.TemperatureHysteresisC,
                curveDto.ProbeIntervalMs,
                curveDto.LastAppliedPercentage);

            return new FanInfo(f.Id, f.Name, f.CurrentSpeed, curve, curveDto is not null);
        }).ToArray();

        return new ControlState(
            fans,
            sensors,
            DataSourceKind.Daemon,
            $"Service online. {fans.Length} fans and {sensors.Length} sensors reported.");
    }

    private static ControlState MockState(string detail)
    {
        var sensors = MockCatalog.Sensors
            .Select(s => new SensorInfo(s.Id, s.Name, s.Temperature))
            .ToArray();

        var pairings = new[] { "sensor-cpu", "sensor-gpu", "sensor-mainboard" };
        var fans = MockCatalog.Fans.Select((f, i) =>
        {
            var sensorId = pairings[i % pairings.Length];
            var sensorTemperature = sensors.FirstOrDefault(s => s.Id == sensorId)?.TemperatureC;
            var curve = new FanCurve(
                sensorId,
                MockCatalog.DefaultPoints,
                DefaultHysteresisC,
                DefaultProbeIntervalMs,
                Interpolate(MockCatalog.DefaultPoints, sensorTemperature));
            return new FanInfo(f.Id, f.Name, f.Speed, curve, true);
        }).ToArray();

        return new ControlState(fans, sensors, DataSourceKind.Mock, detail);
    }

    private static FanCurve DefaultCurve(IReadOnlyList<SensorInfo> sensors)
    {
        return new FanCurve(
            sensors.Count > 0 ? sensors[0].Id : "",
            MockCatalog.DefaultPoints,
            DefaultHysteresisC,
            DefaultProbeIntervalMs,
            null);
    }

    private FanInfo? FindFan(string fanId)
    {
        lock (_gate) return _state.Fans.FirstOrDefault(f => f.Id == fanId);
    }

    private void ClearPendingEdit(string fanId)
    {
        lock (_gate) _pendingEdits.Remove(fanId);
    }

    private void MutateFan(string fanId, Func<FanInfo, FanInfo> mutate, bool markPending = true)
    {
        lock (_gate)
        {
            var fans = _state.Fans.ToArray();
            var index = Array.FindIndex(fans, f => f.Id == fanId);
            if (index < 0) return;
            fans[index] = mutate(fans[index]);
            _state = _state with { Fans = fans };
            if (markPending) _pendingEdits.Add(fanId);
        }

        Changed?.Invoke();
    }

    private float? SensorTemperature(string sensorId)
    {
        lock (_gate) return _state.Sensors.FirstOrDefault(s => s.Id == sensorId)?.TemperatureC;
    }

    private static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException => "Connection timed out.",
        _ => ex.Message,
    };

    private static (double Min, double Max) TemperatureBounds(CurvePoint[] points, int index)
    {
        var min = index > 0 ? points[index - 1].TemperatureC + 1 : 0;
        var max = index < points.Length - 1 ? points[index + 1].TemperatureC - 1 : 100;
        return (Math.Min(min, max), Math.Max(min, max));
    }

    private static int? Interpolate(IReadOnlyList<CurvePoint> points, float? temperatureC)
    {
        if (temperatureC is not { } temp || points.Count == 0) return null;

        var ordered = points.OrderBy(p => p.TemperatureC).ToArray();
        if (temp <= ordered[0].TemperatureC) return ordered[0].Percentage;
        if (temp >= ordered[^1].TemperatureC) return ordered[^1].Percentage;

        for (var i = 1; i < ordered.Length; i++)
        {
            if (temp <= ordered[i].TemperatureC)
            {
                var t = (temp - ordered[i - 1].TemperatureC) /
                        (ordered[i].TemperatureC - ordered[i - 1].TemperatureC);
                return (int)Math.Round(ordered[i - 1].Percentage +
                       t * (ordered[i].Percentage - ordered[i - 1].Percentage));
            }
        }

        return ordered[^1].Percentage;
    }

    private sealed class PollingLease(FanControlService owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.EndPolling();
        }
    }
}
