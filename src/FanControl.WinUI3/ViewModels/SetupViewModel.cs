using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FanControl.WinUI3.Controls;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.ViewModels;

/// <summary>A machine kind as the setup's first step offers it.</summary>
public sealed record MachineChoice(MachineKind Kind)
{
    public string Name => Machines.Name(Kind);

    public string Description => Machines.Description(Kind);

    public override string ToString() => Name;
}

/// <summary>Fans listed together: those that can be controlled, or those that can only be monitored.</summary>
public sealed class FanGroup(bool isMonitorOnly, IEnumerable<FanPlacementViewModel> fans) : List<FanPlacementViewModel>(fans)
{
    public bool IsMonitorOnly => isMonitorOnly;

    public string Title => isMonitorOnly ? "Monitor only" : "Controllable";

    /// <summary>Why the fans can only be monitored.</summary>
    public string Explanation => "The firmware doesn't let these fans be controlled. Their readings are still shown, for information.";

    /// <summary>Lists use this as the group's accessible name.</summary>
    public override string ToString() => Title;
}

/// <summary>
/// The machine setup: what kind of computer this is, then where each fan the service reports sits in it. Nothing is
/// saved until <see cref="Finish"/>; closing the setup otherwise leaves the saved profile as it was.
/// </summary>
public sealed partial class SetupViewModel : ObservableObject
{
    public const int StepCount = 2;

    private readonly MainViewModel _owner;

    /// <summary>Places picked so far by fan id, kept across a change of machine kind where they still fit.</summary>
    private readonly Dictionary<string, FanPlace> _picked;

    /// <summary>True while the list is filled, which picks nothing.</summary>
    private bool _isRebuilding;

    /// <summary>What the last placement did besides placing, e.g. moving a fan off a place that was full.</summary>
    private string _notice = "";

    /// <summary>The open slot under the pointer, named in the hint before it is clicked.</summary>
    private FanPosition _hovered;

    public SetupViewModel(MainViewModel owner, MachineProfile? existing, MachineKind guess)
    {
        _owner = owner;
        Finder = new FanFinderViewModel(owner);
        Finder.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(FanFinderViewModel.SpinningFan)) UpdateModel();
            else if (e.PropertyName is nameof(FanFinderViewModel.TimeLeftText)) RefreshSpinning();
        };
        IsFirstRun = existing is null;
        _picked = existing?.Fans.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, FanPlace>(StringComparer.OrdinalIgnoreCase);

        Choices = Machines.All.Select(kind => new MachineChoice(kind)).ToArray();
        Kind = existing?.Kind ?? guess;
        RebuildFans();
    }

    public IReadOnlyList<MachineChoice> Choices { get; }

    /// <summary>The fans that can be controlled, then those that can only be monitored.</summary>
    public List<FanPlacementViewModel> Fans { get; } = [];

    /// <summary><see cref="Fans"/>, as the list shows them.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<FanGroup> Groups { get; private set; } = [];

    /// <summary>Speeds up the fan being placed, to tell which one it is.</summary>
    public FanFinderViewModel Finder { get; }

    /// <summary>True when no profile was saved before: the setup then offers to skip rather than cancel.</summary>
    public bool IsFirstRun { get; }

    [ObservableProperty]
    public partial MachineKind Kind { get; set; }

    [ObservableProperty]
    public partial int Step { get; set; }

    /// <summary>The fan being placed: picked out on the model, with open slots offered for it.</summary>
    [ObservableProperty]
    public partial FanPlacementViewModel? SelectedFan { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ModelFan> ModelFans { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<FanPosition> OpenPositions { get; private set; } = [];

    /// <summary>What the model shows, in a few words, e.g. "4 of 6 fans placed".</summary>
    [ObservableProperty]
    public partial string PlacedText { get; private set; } = "";

    /// <summary>On the fans step, what to do next with the model.</summary>
    [ObservableProperty]
    public partial string HintText { get; private set; } = "";

    public string KindName => Machines.Name(Kind);

    public IReadOnlyList<string> PositionLabels { get; private set; } = [];

    public IReadOnlyList<FanPosition> PositionOptions { get; private set; } = [];

    /// <summary>Places the fan being placed, then moves on to the next fan that has no place yet.</summary>
    public void PlaceSelected(FanPlace place)
    {
        if (SelectedFan is not { } fan) return;

        // The clicked slot goes away with the redraw, without telling the pointer it left.
        _hovered = FanPosition.None;
        fan.MoveTo(place);
        SelectNext();
    }

    /// <summary>
    /// Moves on to the next fan that has no place yet. If the last one was sped up, so is this one, and the fans that
    /// can be come first: the others are easier once they are the ones left.
    /// </summary>
    public void SelectNext()
    {
        var next = Finder.IsRunning ? Unplaced().FirstOrDefault(fan => fan.Fan.IsControllable) : null;
        if (next is not null) Finder.Start(next.Fan);
        else Finder.Stop();

        SelectedFan = next ?? Unplaced().FirstOrDefault() ?? SelectedFan;
    }

    /// <summary>Makes <paramref name="fan"/> the one being placed and speeds it up, or stops if it is sped up already.</summary>
    public void ToggleSpinUp(FanPlacementViewModel fan)
    {
        if (Finder.SpinningFan == fan.Fan)
        {
            Finder.Stop();
            return;
        }

        Finder.Start(fan.Fan);
        SelectedFan = fan;
    }

    public void SelectFan(string fanId) =>
        SelectedFan = Fans.FirstOrDefault(fan => string.Equals(fan.Fan.Id, fanId, StringComparison.OrdinalIgnoreCase)) ?? SelectedFan;

    /// <summary>The setup as a profile to save.</summary>
    public MachineProfile ToProfile() => new(
        Kind,
        Fans.Where(fan => fan.Position != FanPosition.None)
            .ToDictionary(fan => fan.Fan.Id, fan => fan.Place, StringComparer.OrdinalIgnoreCase));

    /// <summary>Picks up fans that came or went and new readings. Called after every sync of the owner.</summary>
    public void RefreshLive()
    {
        Finder.RefreshLive();

        var reported = ReportedFans().Select(fan => (fan.Id, fan.IsControllable));
        if (!reported.SequenceEqual(Fans.Select(fan => (fan.Fan.Id, fan.IsControllable))))
        {
            RebuildFans();
            return;
        }

        UpdateModel();
    }

    /// <summary>Names the open slot under the pointer in the hint; None when the pointer leaves it.</summary>
    public void HoverSlot(FanPosition position)
    {
        _hovered = position;
        UpdateModel();
    }

    internal void OnPlacementChanged(FanPlacementViewModel fan)
    {
        if (_isRebuilding) return;

        _notice = "";

        // A place holds as many fans as the model draws there. Taking a full one moves its last fan off, so every
        // placed fan stays on the model and the one moved off is next in line to be placed again.
        var sharing = Fans.Where(other => other != fan && other.Position == fan.Position).ToList();
        var capacity = Machines.Capacity(Kind, fan.Position);
        if (fan.Position != FanPosition.None && sharing.Count >= capacity)
        {
            var moved = sharing[^1];
            var room = capacity == 1 ? "one fan" : $"{capacity} fans";
            moved.Position = FanPosition.None;
            _notice = $"{moved.Fan.ShortName} moved off {Machines.Label(fan.Position)}, which has room for {room}.";
        }

        var taken = Fans.Where(other => other != fan).Select(other => other.Place);
        if (Machines.FreeSlot(Kind, fan.Place, taken) is { } place) fan.Slot = place.Slot;

        _picked[fan.Fan.Id] = fan.Place;
        UpdateModel();
    }

    partial void OnKindChanged(MachineKind value)
    {
        _notice = "";
        _hovered = FanPosition.None;
        OnPropertyChanged(nameof(KindName));
        RebuildFans();
    }

    partial void OnStepChanged(int value)
    {
        Finder.Stop();
        UpdateModel();
    }

    partial void OnSelectedFanChanged(FanPlacementViewModel? value)
    {
        _hovered = FanPosition.None;
        Finder.Select(value?.Fan);
        UpdateModel();
    }

    /// <summary>The other fans that have no place yet, from the one after the fan being placed on round.</summary>
    private IEnumerable<FanPlacementViewModel> Unplaced()
    {
        var after = SelectedFan is { } selected ? Fans.IndexOf(selected) + 1 : 0;
        return Fans.Skip(after).Concat(Fans.Take(after)).Where(fan => fan != SelectedFan && fan.Position == FanPosition.None);
    }

    private IEnumerable<FanViewModel> ReportedFans() => _owner.Fans.OrderBy(fan => fan.IsControllable ? 0 : 1);

    private void RebuildFans()
    {
        PositionOptions = (FanPosition[])[FanPosition.None, .. Machines.Positions(Kind)];
        PositionLabels = PositionOptions.Select(Machines.Label).ToArray();

        var selectedId = SelectedFan?.Fan.Id;
        // A place picked for another kind of machine doesn't carry over, nor one that is full here; a graphics card's
        // fans start on the card.
        var places = Machines.Settle(Kind, ReportedFans().Select(fan => (
            fan.Id,
            _picked.TryGetValue(fan.Id, out var picked) && Machines.Fits(Kind, picked.Position)
                ? picked
                : new FanPlace(Machines.Guess(Kind, fan.Icon), 0))));

        _isRebuilding = true;
        Fans.Clear();
        Fans.AddRange(ReportedFans().Select(fan => new FanPlacementViewModel(this, fan, places.GetValueOrDefault(fan.Id))));
        _isRebuilding = false;

        Groups = Fans.GroupBy(fan => fan.IsMonitorOnly).Select(fans => new FanGroup(fans.Key, fans)).ToArray();

        SelectedFan = Fans.FirstOrDefault(fan => fan.Fan.Id == selectedId)
            ?? Fans.FirstOrDefault(fan => fan.Position == FanPosition.None)
            ?? Fans.FirstOrDefault();
        UpdateModel();
    }

    private void UpdateModel()
    {
        var placing = Step == 1;
        ModelFans = Fans.Select(fan => new ModelFan(fan.Fan.Id, fan.Position, fan.Slot, fan.Fan.Rpm, placing && fan == SelectedFan)).ToArray();

        // A new list redraws the model, so only replace it when the open places really change, not on every reading.
        IReadOnlyList<FanPosition> open = placing && SelectedFan is not null ? Machines.Positions(Kind) : [];
        if (!open.SequenceEqual(OpenPositions)) OpenPositions = open;

        Finder.LeadsOn = SelectedFan is { Position: FanPosition.None } && Unplaced().Any(fan => fan.Fan.IsControllable);
        RefreshSpinning();

        var placed = Fans.Count(fan => fan.Position != FanPosition.None);
        PlacedText = Machines.PlacedSummary(placed, Fans.Count);
        var hint = SelectedFan switch
        {
            _ when Fans.Count == 0 => "Fans the service reports will show up here.",
            { } fan when placing && _hovered != FanPosition.None => $"Place {fan.Fan.ShortName} here: {Machines.Label(_hovered)}.",
            { Position: FanPosition.None } fan when Finder.SpinningFan is not null => $"Found {fan.Fan.ShortName}? Pick the + where it sits.",
            { Position: FanPosition.None } fan => $"Placing {fan.Fan.ShortName}: pick a + on the model.",
            { } fan => $"{fan.Fan.ShortName}: {fan.PlacementLabel}. Pick a + to move it.",
            _ => "",
        };
        HintText = _notice.Length > 0 && placing ? $"{_notice} {hint}" : hint;
    }

    private void RefreshSpinning()
    {
        foreach (var fan in Fans) fan.RefreshSpinning();
    }
}

/// <summary>One reported fan in the setup, with the place picked for it.</summary>
public sealed partial class FanPlacementViewModel : ObservableObject
{
    private readonly SetupViewModel _owner;

    public FanPlacementViewModel(SetupViewModel owner, FanViewModel fan, FanPlace place)
    {
        _owner = owner;
        Fan = fan;
        IsControllable = fan.IsControllable;
        Slot = place.Slot;
        Position = place.Position;
    }

    public FanViewModel Fan { get; }

    public bool IsControllable { get; }

    public bool IsMonitorOnly => !IsControllable;

    /// <summary>The places this fan can take, "Not placed" first; the same for every fan of the machine.</summary>
    public IReadOnlyList<string> PositionLabels => _owner.PositionLabels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionIndex), nameof(PlacementLabel), nameof(IsPlaced))]
    public partial FanPosition Position { get; set; }

    /// <summary>Which of the slots at <see cref="Position"/> the fan fills.</summary>
    public int Slot { get; internal set; }

    public FanPlace Place => new(Position, Slot);

    /// <summary>The place as an index into <see cref="PositionLabels"/>, for the row's combo box.</summary>
    public int PositionIndex
    {
        get => Math.Max(0, IndexOf(Position));
        set
        {
            if (value < 0 || value >= _owner.PositionOptions.Count || value == PositionIndex) return;

            _owner.SelectedFan = this;
            MoveTo(new FanPlace(_owner.PositionOptions[value], 0));
        }
    }

    /// <summary>True while the setup runs this fan at full speed, to find it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotSpinning), nameof(SpinUpTip))]
    public partial bool IsSpinning { get; private set; }

    public bool IsNotSpinning => !IsSpinning;

    /// <summary>False while the service can't be reached, and for a fan that can only be monitored.</summary>
    [ObservableProperty]
    public partial bool CanSpinUp { get; private set; }

    /// <summary>Beside the fan's speed: what it's part of or, while it is sped up, for how much longer.</summary>
    [ObservableProperty]
    public partial string Detail { get; private set; } = "";

    public string SpinUpLabel => $"Spin up {Fan.ShortName}";

    public string SpinUpTip => IsSpinning ? $"Stop {Fan.ShortName}" : $"{SpinUpLabel} to find it";

    public string PlacementLabel => Machines.Label(Position);

    public bool IsPlaced => Position != FanPosition.None;

    /// <summary>Puts the fan at <paramref name="place"/>, or in the first free slot there if that one is taken.</summary>
    public void MoveTo(FanPlace place)
    {
        Slot = place.Slot;
        if (Position == place.Position) _owner.OnPlacementChanged(this);
        else Position = place.Position;
    }

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => $"{Fan.ShortName}, {PlacementLabel}";

    partial void OnPositionChanged(FanPosition value) => _owner.OnPlacementChanged(this);

    internal void RefreshSpinning()
    {
        IsSpinning = _owner.Finder.SpinningFan == Fan;
        CanSpinUp = Fan.IsControllable && _owner.Finder.IsConnected;
        Detail = IsSpinning ? _owner.Finder.TimeLeftText : Fan.HardwareName;
    }

    private int IndexOf(FanPosition position)
    {
        for (var i = 0; i < _owner.PositionOptions.Count; i++)
        {
            if (_owner.PositionOptions[i] == position) return i;
        }

        return -1;
    }
}
