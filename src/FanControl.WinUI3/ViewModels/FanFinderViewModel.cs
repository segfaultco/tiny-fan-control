using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI.Dispatching;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// Helps tell which fan is which: it runs one at full speed until it is stopped or another fan is selected. Says what the fan's reading makes of it, since a fan may not speed up, or not alone.
/// </summary>
/// <remarks>The service hands a fan back by itself after <see cref="LimitSeconds"/>, even if the app is gone by then.</remarks>
public sealed partial class FanFinderViewModel : ObservableObject
{
    /// <summary>Same as <c>FanControl.App.FanControlApp.IdentifyLimit</c>.</summary>
    public const int LimitSeconds = 60;

    /// <summary>How long a fan gets to show a higher speed: it spins up in seconds, and its reading is up to 4 s old.</summary>
    private const int PatienceMs = 9000;

    /// <summary>How long a fan takes to reach full speed, or to slow down again, roughly.</summary>
    private const int SpinUpMs = 4000;
    private const int SlowDownMs = 15_000;

    private readonly MainViewModel _owner;
    private readonly DispatcherQueueTimer _clock;

    /// <summary>Each fan's speed, in RPM, from before it was sped up.</summary>
    private readonly Dictionary<string, double> _usualRpm = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fans sped up since <see cref="_usualRpm"/> was read. They may still be slowing down, so they don't count as speeding up along.</summary>
    private readonly HashSet<string> _tried = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The selected fan; while running, the one to speed up.</summary>
    private FanViewModel? _fan;

    /// <summary>The fan the service was last asked to speed up, or null.</summary>
    private string? _asked;

    private bool _asking;
    private long _askedAt;
    private long? _stoppedAt;

    /// <summary>How the last run ended, when there is something to say about it.</summary>
    private string? _note;

    public FanFinderViewModel(MainViewModel owner)
    {
        _owner = owner;

        _clock = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => Update();

        Update();
    }

    /// <summary>False when the machine has no fan that can be sped up.</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; private set; }

    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    /// <summary>The fan being sped up, or null.</summary>
    [ObservableProperty]
    public partial FanViewModel? SpinningFan { get; private set; }

    /// <summary>What the fan being sped up makes of it or, when idle, how the last run ended. May be empty.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>Until the service hands the fan back, e.g. "53 s left".</summary>
    [ObservableProperty]
    public partial string TimeLeftText { get; private set; } = "";

    public bool IsConnected => _owner.IsConnected;

    /// <summary>True when placing the selected fan moves on to another one.</summary>
    public bool LeadsOn
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Update();
        }
    }

    private string? Wanted => IsRunning && _fan is { IsControllable: true } fan ? fan.Id : null;

    /// <summary>Takes note of the selected fan, and stops if that isn't the one being sped up.</summary>
    public void Select(FanViewModel? fan)
    {
        if (ReferenceEquals(fan, _fan)) return;

        if (!string.Equals(fan?.Id, _fan?.Id, StringComparison.OrdinalIgnoreCase))
        {
            _note = null;
            Stop();
        }

        _fan = fan;
        Update();
    }

    /// <summary>Selects <paramref name="fan"/> and speeds it up, in place of any other.</summary>
    public void Start(FanViewModel fan)
    {
        if (!IsConnected || !fan.IsControllable) return;

        if (!IsRunning)
        {
            _note = null;
            if (_stoppedAt is { } stopped && Environment.TickCount64 - stopped >= SlowDownMs)
            {
                _usualRpm.Clear();
                _tried.Clear();
            }

            foreach (var other in _owner.Fans) _usualRpm.TryAdd(other.Id, other.Rpm);
            IsRunning = true;
            _clock.Start();
        }

        _fan = fan;
        Ask();
        Update();
    }

    /// <summary>Hands the fan back to its curve or firmware. Does nothing when not running.</summary>
    public void Stop() => Stop(null);

    /// <summary>Picks up new readings. Called after every sync of the owner.</summary>
    public void RefreshLive()
    {
        var state = _owner.Service.State;
        if (IsRunning && state.Connection == ConnectionStatus.Disconnected)
        {
            _asked = null; // nobody to tell
            Stop(null);
        }
        else if (IsRunning && !_asking && _asked is not null && state.IdentifiedFanId != _asked)
        {
            Stop($"{_fan?.ShortName} is back to its usual speed. Press its icon to spin it up again.");
        }

        Update();
    }

    private void Stop(string? note)
    {
        if (!IsRunning) return;

        IsRunning = false;
        _stoppedAt = Environment.TickCount64;
        _note = note;
        _clock.Stop();
        Ask();
        Update();
    }

    /// <summary>Tells the service which fan to speed up, if any, one request at a time: they could overtake each other.</summary>
    private async void Ask()
    {
        if (_asking) return;

        _asking = true;
        try
        {
            while (!string.Equals(Wanted, _asked, StringComparison.OrdinalIgnoreCase))
            {
                var wanted = Wanted;
                if (wanted is not null && _tried.Add(wanted) && _fan is { IsAuto: false, CurveId: not null } driven)
                {
                    _usualRpm[wanted] = driven.Rpm; // its curve may have changed it since the start
                }

                _askedAt = Environment.TickCount64;
                await _owner.Service.IdentifyFanAsync(wanted);
                _asked = wanted;
                _askedAt = Environment.TickCount64;
            }
        }
        catch (Exception ex)
        {
            _asked = null;
            _note = FanControlService.Describe(ex);
            IsRunning = false;
            _stoppedAt = Environment.TickCount64;
            _clock.Stop();
        }
        finally
        {
            _asking = false;
        }

        Update();
    }

    private void Update()
    {
        IsAvailable = _owner.Fans.Any(fan => fan.IsControllable);
        var elapsedMs = Environment.TickCount64 - _askedAt;
        var secondsLeft = Math.Clamp(LimitSeconds - (elapsedMs / 1000d), 0, LimitSeconds);
        TimeLeftText = Wanted is null ? "" : $"{Math.Ceiling(secondsLeft):0} s left";
        SpinningFan = Wanted is null ? null : _fan;
        Status = Describe(elapsedMs);
    }

    /// <remarks>Without the fan's speed or the time left, which its row shows: a screen reader reads out every change.</remarks>
    private string Describe(long elapsedMs)
    {
        if (!IsRunning || _fan is not { } fan) return _note ?? "";

        if (!fan.HasReading) return $"{fan.ShortName} is at full speed. It doesn't report its speed, so go by sight and sound.";

        if (elapsedMs >= SpinUpMs && SpedUp(fan))
        {
            FanViewModel[] along = elapsedMs < PatienceMs
                ? []
                : _owner.Fans.Where(SpedUpAlong).ToArray();
            return along switch
            {
                [] when LeadsOn => $"{fan.ShortName} is at full speed. Place it and the next one spins up, or press its icon again to stop.",
                [] => $"{fan.ShortName} is at full speed. Press its icon again to stop.",
                [var one] => $"{fan.ShortName} is at full speed. {one.ShortName} sped up with it, so it may be hard to tell them apart.",
                _ => $"{fan.ShortName} is at full speed. {along.Length} other fans sped up with it, so it may be hard to tell them apart.",
            };
        }

        if (elapsedMs < PatienceMs) return $"Speeding up {fan.ShortName}. Look, listen, or feel for moving air.";

        return fan.Rpm == 0
            ? $"{fan.ShortName} isn't turning. If nothing is plugged into that header, leave it unplaced."
            : $"{fan.ShortName} isn't speeding up. It may already be at full speed.";
    }

    /// <summary>Whether the fan turns clearly faster than usual, not just a little as its curve follows the temperature.</summary>
    private bool SpedUp(FanViewModel fan)
    {
        var usual = _usualRpm.GetValueOrDefault(fan.Id);
        return fan.Rpm >= usual + Math.Max(150, usual * 0.15);
    }

    /// <summary>
    /// Whether another fan sped up with the one being found: some firmware only hands over all of its fans at once. One
    /// that a curve drives has its own reasons to.
    /// </summary>
    private bool SpedUpAlong(FanViewModel fan) =>
        (fan.CurveId is null || fan.IsAuto) && !_tried.Contains(fan.Id) && _usualRpm.ContainsKey(fan.Id) && SpedUp(fan);
}
