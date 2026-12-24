using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// The demo's check of the fan headers: each fan that reads 0 RPM runs at full speed in turn, as in the service. A fan
/// that only stopped spins up within a couple of seconds; an empty header gets all six of the service's reads. A fan
/// being identified goes first, and ends the check.
/// </summary>
public sealed partial class DemoDaemonClient
{
    private static readonly TimeSpan SpinsWithin = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SilentFor = TimeSpan.FromSeconds(6);
    private static readonly HeaderCheckDto IdleCheck = new(HeaderCheckStateDto.Idle, []);

    private HeaderCheckDto _headerCheck = IdleCheck;

    /// <summary>When the last check started, or null: none has yet, or its state was set for a snapshot and stays as it is.</summary>
    private long? _checkStartedAt;

    public Task<CurrentSnapshotMessage> StartHeaderCheckAsync(CancellationToken cancellationToken) => RunAsync(() =>
    {
        RequireIdle();

        // The speeds of the last snapshot, as the service reads them before it starts.
        var silent = _fans
            .Where(fan => fan.Control is not null && _rpms.TryGetValue(fan.Id, out var rpm) && rpm < 1)
            .Select(fan => new HeaderCheckFanDto(fan.Id, HeaderCheckOutcomeDto.Waiting))
            .ToArray();
        _checkStartedAt = Environment.TickCount64;
        _headerCheck = new(silent.Length == 0 ? HeaderCheckStateDto.Done : HeaderCheckStateDto.Checking, silent);
        if (_identifiedFanId is not null) EndHeaderCheck();
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> CancelHeaderCheckAsync(CancellationToken cancellationToken) =>
        RunAsync(EndHeaderCheck, cancellationToken);

    /// <summary>The fan the check runs at full speed now, or null.</summary>
    private string? CheckingFanId => _headerCheck.Fans.FirstOrDefault(fan => fan.Outcome == HeaderCheckOutcomeDto.Checking)?.FanId;

    /// <summary>
    /// Debug snapshots only: shows the check of the fan headers in one state, held there. One of idle, checking, second
    /// (the second fan's turn), done and cancelled.
    /// </summary>
    internal void DebugSetHeaderCheck(string state)
    {
        var spins = new HeaderCheckFanDto("demo:fan-6", HeaderCheckOutcomeDto.Spins);
        HeaderCheckFanDto[] Fans(HeaderCheckOutcomeDto first, HeaderCheckOutcomeDto second) =>
            [spins with { Outcome = first }, new("demo:fan-7", second)];

        lock (_gate)
        {
            _checkStartedAt = null;
            _headerCheck = state.ToLowerInvariant() switch
            {
                "checking" => new(HeaderCheckStateDto.Checking, Fans(HeaderCheckOutcomeDto.Checking, HeaderCheckOutcomeDto.Waiting)),
                "second" => new(HeaderCheckStateDto.Checking, Fans(HeaderCheckOutcomeDto.Spins, HeaderCheckOutcomeDto.Checking)),
                "done" => new(HeaderCheckStateDto.Done, Fans(HeaderCheckOutcomeDto.Spins, HeaderCheckOutcomeDto.NoSpeedSignal)),
                "cancelled" => new(HeaderCheckStateDto.Done, Fans(HeaderCheckOutcomeDto.Spins, HeaderCheckOutcomeDto.NotChecked)),
                _ => IdleCheck,
            };
        }
    }

    /// <summary>Ends a check that runs, as the service does when it is cancelled or gives way.</summary>
    private void EndHeaderCheck()
    {
        if (_headerCheck.State != HeaderCheckStateDto.Checking) return;

        _headerCheck = new(
            HeaderCheckStateDto.Done,
            _headerCheck.Fans
                .Select(fan => fan.Outcome is HeaderCheckOutcomeDto.Waiting or HeaderCheckOutcomeDto.Checking ? fan with { Outcome = HeaderCheckOutcomeDto.NotChecked } : fan)
                .ToArray());
    }

    /// <summary>Brings a check that runs up to now: each fan's outcome is in once its time is up.</summary>
    private void MoveHeaderCheckOn()
    {
        if (_headerCheck.State != HeaderCheckStateDto.Checking || _checkStartedAt is not { } startedAt) return;

        var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - startedAt);
        var fans = new HeaderCheckFanDto[_headerCheck.Fans.Count];
        var end = TimeSpan.Zero;
        for (var i = 0; i < fans.Length; i++)
        {
            var outcome = OutcomeOf(_headerCheck.Fans[i].FanId);
            var start = end;
            end += outcome.Outcome == HeaderCheckOutcomeDto.Spins ? SpinsWithin : SilentFor;
            fans[i] = elapsed >= end ? outcome
                : outcome with { Outcome = elapsed >= start ? HeaderCheckOutcomeDto.Checking : HeaderCheckOutcomeDto.Waiting };
        }

        _headerCheck = new(elapsed >= end ? HeaderCheckStateDto.Done : HeaderCheckStateDto.Checking, fans);
    }

    /// <summary>What the check finds on a fan: every demo duty is taken, so a fan either spins or reports nothing.</summary>
    private HeaderCheckFanDto OutcomeOf(string fanId) =>
        new(fanId, _fans.FirstOrDefault(fan => fan.Id == fanId) is { MaxRpm: > 0 } ? HeaderCheckOutcomeDto.Spins : HeaderCheckOutcomeDto.NoSpeedSignal);
}
