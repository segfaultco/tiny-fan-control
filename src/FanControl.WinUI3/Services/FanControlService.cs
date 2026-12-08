using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>
/// Latest state reported by the service, shared by the main window and the tray flyout. It holds no edits:
/// curve drafts live in the view models and only reach the service through <see cref="SaveCurveAsync"/>.
/// </summary>
/// <remarks><see cref="Changed"/> can be raised from any thread; subscribers marshal to their dispatcher.</remarks>
public sealed class FanControlService(IDaemonClient client)
{
    private const int SnapshotTimeoutMs = 2000;
    private const int CommandTimeoutMs = 5000;
    private const int PollIntervalMs = 2000;

    private readonly object _gate = new();
    private ControlState _state = ControlState.Initial;
    private int _sequence;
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
        var sequence = Interlocked.Increment(ref _sequence);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SnapshotTimeoutMs);

            var snapshot = await client.GetSnapshotAsync(timeout.Token).ConfigureAwait(false);
            Publish(sequence, _ => FromSnapshot(snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            var error = ex is OperationCanceledException or TimeoutException
                ? "Make sure the Fan Control service is installed and running."
                : Describe(ex);

            // Keep the last fans so open drafts survive a dropped connection.
            Publish(sequence, state => state with { Connection = ConnectionStatus.Disconnected, Error = error });
        }
    }

    /// <summary>
    /// Creates the curve with <paramref name="curveId"/> or replaces it; its fans leave any other curve. Throws when
    /// the service rejects it or doesn't answer.
    /// </summary>
    public Task SaveCurveAsync(string curveId, FanCurve curve) =>
        RunCommandAsync(token => client.SaveCurveAsync(curveId, curve, token));

    /// <summary>Removes a curve; its fans go back to their firmware. Throws when the service rejects it or doesn't answer.</summary>
    public Task DeleteCurveAsync(string curveId) =>
        RunCommandAsync(token => client.DeleteCurveAsync(curveId, token));

    /// <summary>
    /// Leaves a fan to its firmware (Auto), or lets its curve drive it again (Curve). Throws when the service rejects it
    /// or doesn't answer.
    /// </summary>
    public Task SetFanModeAsync(string fanId, FanModeDto mode) =>
        RunCommandAsync(token => client.SetFanModeAsync(fanId, mode, token));

    /// <summary>Switches the firmware to a thermal profile. Throws when the service rejects it or doesn't answer.</summary>
    public Task SetThermalProfileAsync(string profileId) =>
        RunCommandAsync(token => client.SetThermalProfileAsync(profileId, token));

    /// <summary>
    /// Runs a fan at full speed for up to a minute, so that someone can tell which one it is. Null ends it now. Throws
    /// when the service rejects it or doesn't answer.
    /// </summary>
    public Task IdentifyFanAsync(string? fanId) =>
        RunCommandAsync(token => client.IdentifyFanAsync(fanId, token));

    public static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException or TimeoutException => "The service didn't answer in time.",
        EndOfStreamException => "The service closed the connection without answering. Its log has the details.",
        _ => ex.Message,
    };

    private async Task RunCommandAsync(Func<CancellationToken, Task<CurrentSnapshotMessage>> command)
    {
        using var timeout = new CancellationTokenSource(CommandTimeoutMs);
        var snapshot = await command(timeout.Token).ConfigureAwait(false);

        // A refresh that started before the command must not overwrite its answer with older state.
        Publish(Interlocked.Increment(ref _sequence), _ => FromSnapshot(snapshot));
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

    /// <summary>Applies <paramref name="update"/> unless a newer request has started since <paramref name="sequence"/>.</summary>
    private void Publish(int sequence, Func<ControlState, ControlState> update)
    {
        lock (_gate)
        {
            if (sequence != Volatile.Read(ref _sequence)) return;
            _state = update(_state);
        }

        Changed?.Invoke();
    }

    private static ControlState FromSnapshot(CurrentSnapshotMessage snapshot)
    {
        var sensors = snapshot.Sensors
            .Select(sensor => new SensorInfo(sensor.Id, sensor.Name, sensor.HardwareName, sensor.HardwareKind, sensor.CurrentTemperature))
            .ToArray();

        var curveByFan = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var curves = snapshot.FanCurves.Select(dto =>
        {
            foreach (var fanId in dto.FanIds) curveByFan.TryAdd(fanId, dto.Id);

            var curve = new FanCurve(
                dto.Name,
                dto.SensorId,
                dto.FanIds,
                dto.Points
                    .Select(CurvePoint.FromDto)
                    .OrderBy(point => point.TemperatureC)
                    .ToArray(),
                dto.TemperatureHysteresisC,
                dto.ProbeIntervalMs);

            return new CurveInfo(dto.Id, curve, dto.TargetPercentage, dto.TargetTemperatureC);
        }).ToArray();

        var fans = snapshot.Fans
            .Select(fan => new FanInfo(
                fan.Id,
                fan.Name,
                fan.HardwareName,
                fan.HardwareKind,
                fan.CurrentSpeed,
                fan.Control,
                fan.Mode,
                fan.AppliedPercentage,
                fan.AppliedLevel,
                fan.UploadedTable,
                curveByFan.GetValueOrDefault(fan.Id)))
            .ToArray();

        return new ControlState(curves, fans, sensors, snapshot.Backends, snapshot.Profiles, ConnectionStatus.Connected, null, snapshot.IdentifiedFanId);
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
