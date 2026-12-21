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
    private long _checkStartedAt;

    /// <summary>A check shown as it is, for snapshots, instead of one that moves on with time.</summary>
    private bool _checkFrozen;

    public async Task<CurrentSnapshotMessage> StartHeaderCheckAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            DiscoveryUnderGate();
            RequireIdle();

            // The speeds of the last snapshot, as the service reads them before it starts.
            var silent = _fans
                .Where(fan => fan.Control is not null && _rpms.TryGetValue(fan.Id, out var rpm) && rpm < 1)
                .Select(fan => new HeaderCheckFanDto(fan.Id, HeaderCheckOutcomeDto.Waiting))
                .ToArray();
            _checkFrozen = false;
            _checkStartedAt = Environment.TickCount64;
            _headerCheck = new(silent.Length == 0 ? HeaderCheckStateDto.Done : HeaderCheckStateDto.Checking, silent);
            if (_identifiedFanId is not null) EndCheckUnderGate();
        }

        return Snapshot();
    }

    public async Task<CurrentSnapshotMessage> CancelHeaderCheckAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        lock (_gate) EndCheckUnderGate();

        return Snapshot();
    }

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
            _checkFrozen = true;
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

    /// <summary>Under the gate: ends a check that runs, as the service does when it is cancelled or gives way.</summary>
    private void EndCheckUnderGate()
    {
        if (HeaderCheckUnderGate().State != HeaderCheckStateDto.Checking) return;

        _headerCheck = new(
            HeaderCheckStateDto.Done,
            _headerCheck.Fans
                .Select(fan => fan.Outcome is HeaderCheckOutcomeDto.Waiting or HeaderCheckOutcomeDto.Checking ? fan with { Outcome = HeaderCheckOutcomeDto.NotChecked } : fan)
                .ToArray());
    }

    /// <summary>Under the gate: the check now, each fan's outcome in once its time is up.</summary>
    private HeaderCheckDto HeaderCheckUnderGate()
    {
        if (_checkFrozen || _headerCheck.State != HeaderCheckStateDto.Checking) return _headerCheck;

        var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - _checkStartedAt);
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

        return _headerCheck = new(elapsed >= end ? HeaderCheckStateDto.Done : HeaderCheckStateDto.Checking, fans);
    }

    /// <summary>Under the gate: the fan the check runs at full speed now, or null.</summary>
    private string? CheckingFanUnderGate() =>
        _headerCheck.State == HeaderCheckStateDto.Checking
            ? _headerCheck.Fans.FirstOrDefault(fan => fan.Outcome == HeaderCheckOutcomeDto.Checking)?.FanId
            : null;

    /// <summary>What the check finds on a fan: every demo duty is taken, so a fan either spins or reports nothing.</summary>
    private HeaderCheckFanDto OutcomeOf(string fanId) =>
        new(fanId, _fans.FirstOrDefault(fan => fan.Id == fanId) is { MaxRpm: > 0 } ? HeaderCheckOutcomeDto.Spins : HeaderCheckOutcomeDto.NoSpeedSignal);
}
