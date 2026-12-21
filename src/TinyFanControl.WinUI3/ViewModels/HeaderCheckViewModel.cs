using System;
using System.Linq;
using System.Threading.Tasks;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// Checks the fans that read 0 RPM when the setup reaches the fans, without a click and without showing it: each runs at
/// full speed for a few seconds, one at a time, to tell a fan that stopped from a header with nothing on it. A board
/// reports every header its chip has, plugged in or not, and both read 0 RPM until driven.
/// </summary>
/// <remarks>
/// The fans step lists such a fan only once the check saw it spin, from the service's snapshots. A fan the user spins up
/// goes first: the service ends the check for it, and <see cref="GiveWay"/> lets it start again afterwards.
/// </remarks>
public sealed class HeaderCheckViewModel(MainViewModel owner)
{
    private bool _left;
    private bool _started;
    private Task _starting = Task.CompletedTask;

    /// <summary>True while the service runs the check, as of its latest snapshot.</summary>
    private bool IsChecking => owner.Service.State.HeaderCheck?.State == HeaderCheckStateDto.Checking;

    /// <summary>What the check found on <paramref name="fanId"/>, or null when it didn't check the fan.</summary>
    public static HeaderCheckOutcomeDto? OutcomeOf(ControlState state, string fanId) =>
        state.HeaderCheck?.Fans.FirstOrDefault(fan => string.Equals(fan.FanId, fanId, StringComparison.OrdinalIgnoreCase))?.Outcome;

    /// <summary>
    /// Whether to start the check: once per visit to the fans, when some fan the service can drive reads 0 RPM and no
    /// check has told about it yet.
    /// </summary>
    public bool IsNeeded()
    {
        var state = owner.Service.State;
        if (_started || !_starting.IsCompleted || _left || !owner.IsConnected || state.HeaderCheck is null || IsChecking) return false;

        return state.Fans.Any(fan => fan.IsControllable && fan.Rpm is < 1f && OutcomeOf(state, fan.Id) is null or HeaderCheckOutcomeDto.NotChecked);
    }

    /// <summary>Starts the check, once <see cref="IsNeeded"/> said so.</summary>
    public void Start()
    {
        _started = true;
        _starting = StartAsync();
    }

    /// <summary>The user spins up a fan, which ends the check: it may start again for the fans it didn't reach.</summary>
    public void GiveWay() => _started = false;

    /// <summary>The setup went to another step: a check still running stops, and starts again on the next visit.</summary>
    public void Pause()
    {
        _started = false;
        _ = StopAsync();
    }

    /// <summary>Stops a check still running: the setup is closing, so nobody would see it end.</summary>
    public void Leave()
    {
        _left = true;
        Pause();
    }

    private async Task StartAsync()
    {
        try
        {
            await owner.Service.StartHeaderCheckAsync();
        }
        catch (Exception)
        {
            // Turned down or unreachable: the fans that read 0 RPM stay out of the list until the next visit asks again.
        }
    }

    private async Task StopAsync()
    {
        // One being started counts too: wait for the service to have it, then stop it.
        await _starting;
        if (!IsChecking) return;

        try
        {
            await owner.Service.CancelHeaderCheckAsync();
        }
        catch (Exception)
        {
            // The service ends the check by itself, within seconds.
        }
    }
}
