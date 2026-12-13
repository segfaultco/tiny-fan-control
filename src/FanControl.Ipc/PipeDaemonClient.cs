using System.Runtime.Versioning;

namespace FanControl.Ipc;

/// <summary>Talks to FanControl.Service over its named pipe, one connection per request.</summary>
[SupportedOSPlatform("windows")]
public sealed class PipeDaemonClient : IDaemonClient
{
    /// <summary>How long the service may take to answer. Setting a fan or a profile can be slow hardware work.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The same for diagnostics, accepting a fan control, which opens its backend again, and cancelling a test, which
    /// waits for its fan to be handed back. The service ends itself when a tick takes longer than a minute, and they hold
    /// one up.
    /// </summary>
    private static readonly TimeSpan SlowAnswerTimeout = TimeSpan.FromSeconds(30);

    private readonly StreamProtocol _protocol = new();

    /// <summary>The name the service listens on; tests use their own, apart from a running service's.</summary>
    internal string PipeName { get; init; } = ServicePipe.Name;

    /// <summary>How long to wait for a turn. A service that isn't running has no pipe, and one would be waited for forever.</summary>
    internal TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) =>
        SendAsync(new RequestSnapshotMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> SaveCurveAsync(SaveFanCurveMessage curve, CancellationToken cancellationToken) =>
        SendAsync(curve, cancellationToken);

    public Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken) =>
        SendAsync(new DeleteFanCurveMessage(curveId), cancellationToken);

    public Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken) =>
        SendAsync(new SetFanModeMessage(fanId, mode), cancellationToken);

    public Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken) =>
        SendAsync(new SetThermalProfileMessage(profileId), cancellationToken);

    public Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken) =>
        SendAsync(new IdentifyFanMessage(fanId), cancellationToken);

    public Task<CurrentSnapshotMessage> CheckForUpdatesAsync(CancellationToken cancellationToken) =>
        SendAsync(new CheckForUpdatesMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> InstallUpdateAsync(CancellationToken cancellationToken) =>
        SendAsync(new InstallUpdateMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> SetUpdateChecksAsync(bool automatic, CancellationToken cancellationToken) =>
        SendAsync(new SetUpdateChecksMessage(automatic), cancellationToken);

    public Task<CurrentSnapshotMessage> StartDiscoveryAsync(CancellationToken cancellationToken) =>
        SendAsync(new StartDiscoveryMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken) =>
        SendAsync(new TestDiscoveryCandidateMessage(candidate), cancellationToken);

    public Task<CurrentSnapshotMessage> AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken) =>
        SendAsync(new AcceptDiscoveryCandidateMessage(candidate), cancellationToken);

    public Task<CurrentSnapshotMessage> CancelDiscoveryAsync(CancellationToken cancellationToken) =>
        SendAsync(new CancelDiscoveryMessage(), cancellationToken);

    public async Task<string> GetDiagnosticsAsync(CancellationToken cancellationToken) =>
        (await AskAsync<DiagnosticsMessage>(new RequestDiagnosticsMessage(), cancellationToken).ConfigureAwait(false)).Report;

    private Task<CurrentSnapshotMessage> SendAsync(IMessage message, CancellationToken cancellationToken) =>
        AskAsync<CurrentSnapshotMessage>(message, cancellationToken);

    private async Task<T> AskAsync<T>(IMessage message, CancellationToken cancellationToken) where T : IMessage =>
        await AskAsync(message, cancellationToken).ConfigureAwait(false) switch
        {
            T expected => expected,
            RequestFailedMessage failed => throw new DaemonException(failed.Reason),
            var answer => throw new DaemonException($"The Fan Control service gave an unexpected answer: {answer.Identifier}."),
        };

    private async Task<IMessage> AskAsync(IMessage message, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            patience.CancelAfter(ConnectTimeout);
            await using var pipe = await ServicePipe.ConnectAsync(PipeName, patience.Token).ConfigureAwait(false);

            patience.CancelAfter(message is RequestDiagnosticsMessage or AcceptDiscoveryCandidateMessage or CancelDiscoveryMessage
                ? SlowAnswerTimeout
                : AnswerTimeout);
            return await _protocol.RequestAsync(pipe, message, patience.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new DaemonException(
                exception switch
                {
                    OperationCanceledException => "The Fan Control service isn't answering. Make sure it is installed and running.",
                    EndOfStreamException => "The Fan Control service closed the connection without answering. Its log has the details.",
                    _ => exception.Message,
                },
                exception);
        }
    }
}
