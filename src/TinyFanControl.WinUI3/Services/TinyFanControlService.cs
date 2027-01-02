using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TinyFanControl.Diagnostics;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// Latest state reported by the service, shared by the main window and the tray flyout. It holds no edits:
/// curve drafts live in the view models and only reach the service through <see cref="SaveCurveAsync"/>.
/// </summary>
/// <remarks><see cref="Changed"/> can be raised from any thread; subscribers marshal to their dispatcher.</remarks>
public sealed class TinyFanControlService(IDaemonClient client, IServiceHost host)
{
    private const int PollIntervalMs = 2000;
    private const int MaxDisconnectedPollMs = 15000;

    /// <summary>How long a service that runs may take to answer for the first time before Windows is asked about it.</summary>
    private const int FirstAnswerMs = 100;

    private readonly object _gate = new();
    private volatile ControlState _state = ControlState.Initial;
    private int _sequence;
    private int _pollingLeases;

    /// <summary>
    /// Ends the one loop that polls; null while nobody has a lease. Never disposed: it has no timer to
    /// stop, and a refresh may still be using its token.
    /// </summary>
    private CancellationTokenSource? _polling;

    public event Action? Changed;

    /// <summary>Debug snapshots only: the client the state comes from, e.g. the demo's.</summary>
    internal IDaemonClient Client => client;

    public ControlState State => _state;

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
                _polling = new CancellationTokenSource();
                _ = PollAsync(_polling.Token);
            }
        }

        return new PollingLease(this);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var sequence = Interlocked.Increment(ref _sequence);

        try
        {
            var request = client.GetSnapshotAsync(cancellationToken);
            if (_state.Connection == ConnectionStatus.Connecting) await PublishAbsenceAsync(request, sequence).ConfigureAwait(false);

            var snapshot = await request.ConfigureAwait(false);
            Publish(sequence, _ => FromSnapshot(snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Keep the last fans so open drafts survive a dropped connection.
            var problem = ex switch
            {
                DaemonException { InnerException: ProtocolMismatchException } => ServiceProblem.VersionMismatch,

                // Something else has the service's pipe, so how the service is says nothing.
                DaemonException { InnerException: UnauthorizedAccessException } => ServiceProblem.Unknown,
                _ => host.Diagnose(),
            };
            Publish(sequence, state => state with { Connection = ConnectionStatus.Disconnected, Error = ex.Message, Problem = problem });
        }
    }

    /// <summary>
    /// Says that the service can't be reached as soon as Windows knows that it doesn't run, while <paramref name="request"/>
    /// goes on: connecting to it only fails after seconds, and until then the window has nothing to show.
    /// </summary>
    private async Task PublishAbsenceAsync(Task request, int sequence)
    {
        if (await Task.WhenAny(request, Task.Delay(FirstAnswerMs)).ConfigureAwait(false) == request) return;

        // It may still answer, or its failure says more.
        var problem = host.Diagnose();
        if (problem is ServiceProblem.NotAnswering or ServiceProblem.Unknown) return;

        Publish(sequence, state => state with { Connection = ConnectionStatus.Disconnected, Problem = problem });
    }

    /// <inheritdoc cref="IServiceHost.StartAsync"/>
    public Task<bool> StartAsync() => host.StartAsync();

    /// <inheritdoc cref="IServiceHost.RestartAsync"/>
    public Task<bool> RestartAsync() => host.RestartAsync();

    /// <summary>
    /// Creates the curve with <paramref name="curveId"/> or replaces it; its fans leave any other curve. Throws when
    /// the service rejects it or doesn't answer.
    /// </summary>
    public Task SaveCurveAsync(string curveId, FanCurve curve) =>
        RunCommandAsync(client.SaveCurveAsync(
            new SaveFanCurveMessage(
                curveId,
                curve.Name,
                curve.SensorId,
                curve.FanIds,
                curve.Points.Select(point => point.ToDto()).ToArray(),
                curve.HysteresisC,
                curve.ProbeIntervalMs),
            CancellationToken.None));

    /// <summary>Removes a curve; its fans go back to their firmware. Throws when the service rejects it or doesn't answer.</summary>
    public Task DeleteCurveAsync(string curveId) =>
        RunCommandAsync(client.DeleteCurveAsync(curveId, CancellationToken.None));

    /// <summary>
    /// Leaves a fan to its firmware (Auto), or lets its curve drive it again (Curve). Throws when the service rejects it
    /// or doesn't answer.
    /// </summary>
    public Task SetFanModeAsync(string fanId, FanModeDto mode) =>
        RunCommandAsync(client.SetFanModeAsync(fanId, mode, CancellationToken.None));

    /// <summary>Switches the firmware to a thermal profile. Throws when the service rejects it or doesn't answer.</summary>
    public Task SetThermalProfileAsync(string profileId) =>
        RunCommandAsync(client.SetThermalProfileAsync(profileId, CancellationToken.None));

    /// <summary>
    /// Runs a fan at full speed for up to a minute, so that someone can tell which one it is. Null ends it now. Throws
    /// when the service rejects it or doesn't answer.
    /// </summary>
    public Task IdentifyFanAsync(string? fanId) =>
        RunCommandAsync(client.IdentifyFanAsync(fanId, CancellationToken.None));

    /// <summary>Looks for a newer version. Throws when the service doesn't update itself or doesn't answer.</summary>
    public Task CheckForUpdatesAsync() =>
        RunCommandAsync(client.CheckForUpdatesAsync(CancellationToken.None));

    /// <summary>
    /// Starts to download and install the latest version, for which the app has to close in the end. Throws when the service
    /// doesn't update itself or doesn't answer.
    /// </summary>
    public Task InstallUpdateAsync() =>
        RunCommandAsync(client.InstallUpdateAsync(CancellationToken.None));

    /// <summary>
    /// Turns the checks for updates that nobody asked for on or off. Throws when the service doesn't update itself or
    /// doesn't answer.
    /// </summary>
    public Task SetUpdateChecksAsync(bool automatic) =>
        RunCommandAsync(client.SetUpdateChecksAsync(automatic, CancellationToken.None));

    /// <summary>
    /// Starts looking for the machine's fan controls: it reads the firmware's tables and writes nothing. The snapshots that follow
    /// show how far it is. Throws when the service can't look, or is already looking or testing.
    /// </summary>
    public Task StartDiscoveryAsync() =>
        RunCommandAsync(client.StartDiscoveryAsync(CancellationToken.None));

    /// <summary>
    /// Tests the control of a candidate the last search found: it writes to the hardware, after the user agreed to.
    /// The service limits the test, as the candidate's steps say, and reports whether it restored firmware control.
    /// </summary>
    public Task TestDiscoveryCandidateAsync(int candidate) =>
        RunCommandAsync(client.TestDiscoveryCandidateAsync(candidate, CancellationToken.None));

    /// <summary>Uses a candidate from now on: its fan then shows up among the fans the service reports.</summary>
    public Task AcceptDiscoveryCandidateAsync(int candidate) =>
        RunCommandAsync(client.AcceptDiscoveryCandidateAsync(candidate, CancellationToken.None));

    /// <summary>Stops a search or a test, handing the fan back to its firmware.</summary>
    public Task CancelDiscoveryAsync() =>
        RunCommandAsync(client.CancelDiscoveryAsync(CancellationToken.None));

    /// <summary>
    /// Starts checking the fan headers: each fan that can be driven but reads 0 RPM runs at full speed for a few seconds,
    /// one at a time. The snapshots that follow show how far it is. Throws while a search or test of fan controls runs.
    /// </summary>
    public Task StartHeaderCheckAsync() =>
        RunCommandAsync(client.StartHeaderCheckAsync(CancellationToken.None));

    /// <summary>Stops a check of the fan headers, handing the fan it runs back to its curve.</summary>
    public Task CancelHeaderCheckAsync() =>
        RunCommandAsync(client.CancelHeaderCheckAsync(CancellationToken.None));

    /// <summary>
    /// Saves a zip on the desktop with what it takes to diagnose a problem, whether or not the service answers. Throws
    /// when it can't be written.
    /// </summary>
    public Task<SavedDiagnostics> SaveDiagnosticsAsync() =>
        DiagnosticsFile.SaveAsync(DiagnosticsFile.NewPath(), client, new DiagnosticsOptions(), CancellationToken.None);

    private async Task RunCommandAsync(Task<CurrentSnapshotMessage> command)
    {
        var snapshot = await command.ConfigureAwait(false);

        // A refresh that started before the command must not overwrite its answer with older state.
        Publish(Interlocked.Increment(ref _sequence), _ => FromSnapshot(snapshot));
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var delayMs = PollIntervalMs;
        while (!cancellationToken.IsCancellationRequested)
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);

            // Back off gently while the service is down instead of retrying every 2 seconds forever.
            delayMs = State.Connection == ConnectionStatus.Connected
                ? PollIntervalMs
                : Math.Min(delayMs * 2, MaxDisconnectedPollMs);

            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void EndPolling()
    {
        CancellationTokenSource polling;
        lock (_gate)
        {
            if (--_pollingLeases > 0) return;

            polling = _polling!;
            _polling = null;
        }

        polling.Cancel();
        if (client is PipeDaemonClient pipeClient) pipeClient.CloseConnection();
    }

    /// <summary>Applies <paramref name="update"/> unless a newer request has started since <paramref name="sequence"/>.</summary>
    private void Publish(int sequence, Func<ControlState, ControlState> update)
    {
        lock (_gate)
        {
            if (sequence != Volatile.Read(ref _sequence)) return;

            // Suppress duplicate UI sync storms when consecutive polls fail with the exact same disconnect error.
            var next = update(_state);
            if (next == _state) return;

            _state = next;
        }

        Changed?.Invoke();
    }

    private static ControlState FromSnapshot(CurrentSnapshotMessage snapshot)
    {
        var sensors = snapshot.Sensors
            .Select(sensor => new SensorInfo(sensor.Id, sensor.Name, sensor.HardwareName, sensor.HardwareKind, sensor.CurrentTemperature, sensor.Recent))
            .ToArray();

        var curves = snapshot.FanCurves
            .Select(curve => new CurveInfo(
                curve.Id,
                new FanCurve(
                    curve.Name,
                    curve.SensorId,
                    curve.FanIds,
                    curve.Points
                        .Select(CurvePoint.FromDto)
                        .OrderBy(point => point.TemperatureC)
                        .ToArray(),
                    curve.TemperatureHysteresisC,
                    curve.ProbeIntervalMs),
                curve.TargetPercentage,
                curve.TargetTemperatureC))
            .ToArray();

        var curveByFan = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var curve in curves)
        {
            foreach (var fanId in curve.Curve.FanIds) curveByFan.TryAdd(fanId, curve.Id);
        }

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
                fan.RunningPercentage,
                curveByFan.GetValueOrDefault(fan.Id),
                fan.Recent))
            .ToArray();

        return new ControlState(curves, fans, sensors, snapshot.Backends, snapshot.Profiles, ConnectionStatus.Connected, null, snapshot.IdentifiedFanId, snapshot.Update, snapshot.Discovery, snapshot.HeaderCheck);
    }

    // Never crosses the WinRT ABI.
#pragma warning disable CsWinRT1028
    private sealed class PollingLease(TinyFanControlService owner) : IDisposable
#pragma warning restore CsWinRT1028
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.EndPolling();
        }
    }
}
