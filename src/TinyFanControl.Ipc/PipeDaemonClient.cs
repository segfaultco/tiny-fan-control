using System.IO.Pipes;

namespace TinyFanControl.Ipc;

/// <summary>
/// Talks to TinyFanControl.Service over its named pipe, reusing one connected pipe across requests so polling avoids
/// per-request pipe creation, ACL checks, and handshakes.
/// </summary>
public sealed class PipeDaemonClient : IDaemonClient, IDisposable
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
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The open pipe, and the stream that reads ahead from it.</summary>
    private (NamedPipeClientStream Pipe, BufferedStream Answers)? _connection;

    /// <summary>The name the service listens on; tests use their own, apart from a running service's.</summary>
    internal string PipeName { get; init; } = ServicePipe.Name;

    /// <summary>How long to wait for a turn. A service that isn't running has no pipe, and one would be waited for forever.</summary>
    internal TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Closes any cached connection (for example when polling stops so no idle pipe stays open).</summary>
    public void CloseConnection()
    {
        if (!_gate.Wait(0))
        {
            return;
        }

        try
        {
            ResetConnection();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        ResetConnection();
        _gate.Dispose();
    }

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

    public Task<CurrentSnapshotMessage> StartHeaderCheckAsync(CancellationToken cancellationToken) =>
        SendAsync(new StartHeaderCheckMessage(), cancellationToken);

    public Task<CurrentSnapshotMessage> CancelHeaderCheckAsync(CancellationToken cancellationToken) =>
        SendAsync(new CancelHeaderCheckMessage(), cancellationToken);

    public async Task<string> GetDiagnosticsAsync(CancellationToken cancellationToken) =>
        (await AskAsync<DiagnosticsMessage>(new RequestDiagnosticsMessage(), cancellationToken).ConfigureAwait(false)).Report;

    private Task<CurrentSnapshotMessage> SendAsync(IMessage message, CancellationToken cancellationToken) =>
        AskAsync<CurrentSnapshotMessage>(message, cancellationToken);

    private async Task<T> AskAsync<T>(IMessage message, CancellationToken cancellationToken) where T : IMessage =>
        await AskAsync(message, cancellationToken).ConfigureAwait(false) switch
        {
            T expected => expected,
            RequestFailedMessage failed => throw new DaemonException(failed.Reason),
            var answer => throw new DaemonException($"The TinyFanControl service gave an unexpected answer: {answer.Identifier}."),
        };

    private async Task<IMessage> AskAsync(IMessage message, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var answerTimeout = message is RequestDiagnosticsMessage or AcceptDiscoveryCandidateMessage or CancelDiscoveryMessage or CancelHeaderCheckMessage
                ? SlowAnswerTimeout
                : AnswerTimeout;

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (_connection is var (open, openAnswers))
            {
                var written = false;
                try
                {
                    patience.CancelAfter(answerTimeout);
                    await _protocol.WriteAsync(open, message, patience.Token).ConfigureAwait(false);
                    written = true;
                    return await _protocol.ReadAsync(openAnswers, patience.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException or ObjectDisposedException
                    && !cancellationToken.IsCancellationRequested
                    && (!written || IsPureRead(message)))
                {
                    // The service has restarted or closed an idle connection, so ask again below, over a new one.
                    // StreamProtocol.WriteAsync sends the whole frame in one write without a separate flush, so a failed write
                    // never delivered a complete request and resending stays safe. Once written, the service may already have
                    // acted on it, so only pure reads may be sent again.
                }
            }

            ResetConnection();
            patience.CancelAfter(ConnectTimeout);
            var pipe = await ServicePipe.ConnectAsync(PipeName, patience.Token).ConfigureAwait(false);
            var answers = new BufferedStream(pipe);
            _connection = (pipe, answers);

            patience.CancelAfter(answerTimeout);
            return await _protocol.RequestWithHandshakeAsync(pipe, answers, message, patience.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            ResetConnection();
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw WrapException(exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ResetConnection()
    {
        // The stream around the pipe only reads, so it has nothing of its own to flush or close.
        _connection?.Pipe.Dispose();
        _connection = null;
    }

    private static bool IsPureRead(IMessage message) =>
        message is RequestSnapshotMessage or RequestDiagnosticsMessage;

    private static DaemonException WrapException(Exception exception) =>
        new(
            exception switch
            {
                OperationCanceledException => "The TinyFanControl service isn't answering. Make sure it is installed and running.",
                EndOfStreamException => "The TinyFanControl service closed the connection without answering. Its log has the details.",
                _ => exception.Message,
            },
            exception);
}
