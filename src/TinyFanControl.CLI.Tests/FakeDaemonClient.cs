using TinyFanControl.Ipc;

namespace TinyFanControl.CLI.Tests;

/// <summary>A service that keeps what it was sent, and answers with <see cref="Snapshot"/>, plus any curve it was sent, or fails with <see cref="Failure"/>.</summary>
internal sealed class FakeDaemonClient : IDaemonClient
{
    public CurrentSnapshotMessage Snapshot { get; set; } = new([], [], [], [], []);

    public Exception? Failure { get; set; }

    public List<IMessage> Sent { get; } = [];

    /// <summary>What discovery shows in the next answers, one an answer; the last one stays.</summary>
    public Queue<DiscoveryDto> Discoveries { get; } = [];

    /// <summary>Called with how many requests there were, on each one.</summary>
    public Action<int>? OnRequest { get; set; }

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) => AnswerAsync(new RequestSnapshotMessage());

    public Task<CurrentSnapshotMessage> SaveCurveAsync(SaveFanCurveMessage curve, CancellationToken cancellationToken)
    {
        var name = curve.Name.Length > 0 ? curve.Name : "Named by the service";
        Snapshot = Snapshot with { FanCurves = [.. Snapshot.FanCurves, new(curve.CurveId, name, curve.SensorId, curve.FanIds, curve.TemperatureHysteresisC, curve.ProbeIntervalMs, null, null, curve.Points)] };
        return AnswerAsync(curve);
    }

    public Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken) => AnswerAsync(new DeleteFanCurveMessage(curveId));

    public Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken) => AnswerAsync(new SetFanModeMessage(fanId, mode));

    public Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken) => AnswerAsync(new SetThermalProfileMessage(profileId));

    public Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken) => AnswerAsync(new IdentifyFanMessage(fanId));

    public Task<CurrentSnapshotMessage> CheckForUpdatesAsync(CancellationToken cancellationToken) => AnswerAsync(new CheckForUpdatesMessage());

    public Task<CurrentSnapshotMessage> InstallUpdateAsync(CancellationToken cancellationToken) => AnswerAsync(new InstallUpdateMessage());

    public Task<CurrentSnapshotMessage> SetUpdateChecksAsync(bool automatic, CancellationToken cancellationToken) => AnswerAsync(new SetUpdateChecksMessage(automatic));

    public Task<CurrentSnapshotMessage> StartDiscoveryAsync(CancellationToken cancellationToken) => AnswerAsync(new StartDiscoveryMessage());

    public Task<CurrentSnapshotMessage> TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken) =>
        AnswerAsync(new TestDiscoveryCandidateMessage(candidate));

    public Task<CurrentSnapshotMessage> AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken) =>
        AnswerAsync(new AcceptDiscoveryCandidateMessage(candidate));

    public Task<CurrentSnapshotMessage> CancelDiscoveryAsync(CancellationToken cancellationToken) => AnswerAsync(new CancelDiscoveryMessage());

    public Task<CurrentSnapshotMessage> StartHeaderCheckAsync(CancellationToken cancellationToken) => AnswerAsync(new StartHeaderCheckMessage());

    public Task<CurrentSnapshotMessage> CancelHeaderCheckAsync(CancellationToken cancellationToken) => AnswerAsync(new CancelHeaderCheckMessage());

    public Task<string> GetDiagnosticsAsync(CancellationToken cancellationToken) =>
        Failure is null ? Task.FromResult("What the service says.") : Task.FromException<string>(Failure);

    private Task<CurrentSnapshotMessage> AnswerAsync(IMessage request)
    {
        Sent.Add(request);
        if (Discoveries.TryDequeue(out var discovery))
            Snapshot = Snapshot with { Discovery = discovery };

        OnRequest?.Invoke(Sent.Count);
        return Failure is null ? Task.FromResult(Snapshot) : Task.FromException<CurrentSnapshotMessage>(Failure);
    }
}
