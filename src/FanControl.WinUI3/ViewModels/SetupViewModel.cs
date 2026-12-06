using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

/// <summary>
/// The machine setup: what kind of computer this is, then where each fan the service reports sits in it. Nothing is
/// saved until <see cref="Finish"/>; closing the setup otherwise leaves the saved profile as it was.
/// </summary>
public sealed partial class SetupViewModel : ObservableObject
{
    public const int StepCount = 2;

    private readonly MainViewModel _owner;

    /// <summary>Positions picked so far by fan id, kept across a change of machine kind where they still fit.</summary>
    private readonly Dictionary<string, FanPosition> _picked;

    /// <summary>What the last placement did besides placing, e.g. moving a fan off a place that was full.</summary>
    private string _notice = "";

    /// <summary>The open slot under the pointer, named in the hint before it is clicked.</summary>
    private FanPosition _hovered;

    public SetupViewModel(MainViewModel owner, MachineProfile? existing, MachineKind guess)
    {
        _owner = owner;
        IsFirstRun = existing is null;
        _picked = existing?.Fans.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, FanPosition>(StringComparer.OrdinalIgnoreCase);

        Choices = Machines.All.Select(kind => new MachineChoice(kind)).ToArray();
        Kind = existing?.Kind ?? guess;
        RebuildFans();
    }

    public IReadOnlyList<MachineChoice> Choices { get; }

    public ObservableCollection<FanPlacementViewModel> Fans { get; } = [];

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
    public void PlaceSelected(FanPosition position)
    {
        if (SelectedFan is not { } fan) return;

        // The clicked slot goes away with the redraw, without telling the pointer it left.
        _hovered = FanPosition.None;
        fan.Position = position;
        SelectedFan = Fans.Skip(Fans.IndexOf(fan) + 1).Concat(Fans).FirstOrDefault(other => other.Position == FanPosition.None) ?? fan;
    }

    public void SelectFan(string fanId) =>
        SelectedFan = Fans.FirstOrDefault(fan => string.Equals(fan.Fan.Id, fanId, StringComparison.OrdinalIgnoreCase)) ?? SelectedFan;

    /// <summary>The setup as a profile to save.</summary>
    public MachineProfile ToProfile() => new(
        Kind,
        Fans.Where(fan => fan.Position != FanPosition.None)
            .ToDictionary(fan => fan.Fan.Id, fan => fan.Position, StringComparer.OrdinalIgnoreCase));

    /// <summary>Picks up fans that came or went and new readings. Called after every sync of the owner.</summary>
    public void RefreshLive()
    {
        var ids = _owner.Fans.Select(fan => fan.Id).ToArray();
        if (!ids.SequenceEqual(Fans.Select(fan => fan.Fan.Id)))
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
        _picked[fan.Fan.Id] = fan.Position;
        _notice = "";

        // A place holds as many fans as the model draws there. Taking a full one moves its last fan off, so every
        // placed fan stays on the model and the one moved off is next in line to be placed again.
        var sharing = Fans.Where(other => other != fan && other.Position == fan.Position).ToList();
        var capacity = Machines.Capacity(fan.Position);
        if (fan.Position != FanPosition.None && sharing.Count >= capacity)
        {
            var moved = sharing[^1];
            var room = capacity == 1 ? "one fan" : $"{capacity} fans";
            moved.Position = FanPosition.None;
            _notice = $"{moved.Fan.ShortName} moved off {Machines.Label(fan.Position)}, which has room for {room}.";
        }

        UpdateModel();
    }

    partial void OnKindChanged(MachineKind value)
    {
        _notice = "";
        _hovered = FanPosition.None;
        OnPropertyChanged(nameof(KindName));
        RebuildFans();
    }

    partial void OnStepChanged(int value) => UpdateModel();

    partial void OnSelectedFanChanged(FanPlacementViewModel? value)
    {
        _hovered = FanPosition.None;
        UpdateModel();
    }

    private void RebuildFans()
    {
        PositionOptions = (FanPosition[])[FanPosition.None, .. Machines.Positions(Kind)];
        PositionLabels = PositionOptions.Select(Machines.Label).ToArray();

        var selectedId = SelectedFan?.Fan.Id;
        Fans.Clear();
        foreach (var fan in _owner.Fans)
        {
            // A place picked for another kind of machine doesn't carry over; a graphics card's fans start on the card.
            var position = _picked.TryGetValue(fan.Id, out var picked) && Machines.Fits(Kind, picked)
                ? picked
                : Machines.Guess(Kind, fan.Icon);
            Fans.Add(new FanPlacementViewModel(this, fan, position));
        }

        SelectedFan = Fans.FirstOrDefault(fan => fan.Fan.Id == selectedId)
            ?? Fans.FirstOrDefault(fan => fan.Position == FanPosition.None)
            ?? Fans.FirstOrDefault();
        UpdateModel();
    }

    private void UpdateModel()
    {
        var placing = Step == 1;
        var slots = new Dictionary<FanPosition, int>();
        ModelFans = Fans.Select(fan =>
        {
            var slot = fan.Position == FanPosition.None ? 0 : slots.GetValueOrDefault(fan.Position);
            if (fan.Position != FanPosition.None) slots[fan.Position] = slot + 1;
            return new ModelFan(fan.Fan.Id, fan.Position, slot, fan.Fan.Rpm, placing && fan == SelectedFan);
        }).ToArray();

        // A new list redraws the model, so only replace it when the open places really change, not on every reading.
        IReadOnlyList<FanPosition> open = placing && SelectedFan is { } selected
            ? Machines.Positions(Kind).Where(position => position != selected.Position).ToArray()
            : Array.Empty<FanPosition>();
        if (!open.SequenceEqual(OpenPositions)) OpenPositions = open;

        var placed = Fans.Count(fan => fan.Position != FanPosition.None);
        PlacedText = Machines.PlacedSummary(placed, Fans.Count);
        var hint = SelectedFan switch
        {
            _ when Fans.Count == 0 => "Fans the service reports will show up here.",
            { } fan when placing && _hovered != FanPosition.None => $"Place {fan.Fan.ShortName} here: {Machines.Label(_hovered)}.",
            { Position: FanPosition.None } fan => $"Placing {fan.Fan.ShortName}: pick a + on the model.",
            { } fan => $"{fan.Fan.ShortName}: {fan.PlacementLabel}. Pick a + to move it.",
            _ => "",
        };
        HintText = _notice.Length > 0 && placing ? $"{_notice} {hint}" : hint;
    }
}

/// <summary>One reported fan in the setup, with the place picked for it.</summary>
public sealed partial class FanPlacementViewModel : ObservableObject
{
    private readonly SetupViewModel _owner;

    public FanPlacementViewModel(SetupViewModel owner, FanViewModel fan, FanPosition position)
    {
        _owner = owner;
        Fan = fan;
        Position = position;
    }

    public FanViewModel Fan { get; }

    /// <summary>The places this fan can take, "Not placed" first; the same for every fan of the machine.</summary>
    public IReadOnlyList<string> PositionLabels => _owner.PositionLabels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionIndex), nameof(PlacementLabel), nameof(IsPlaced))]
    public partial FanPosition Position { get; set; }

    /// <summary>The place as an index into <see cref="PositionLabels"/>, for the row's combo box.</summary>
    public int PositionIndex
    {
        get => Math.Max(0, IndexOf(Position));
        set
        {
            if (value >= 0 && value < _owner.PositionOptions.Count) Position = _owner.PositionOptions[value];
        }
    }

    public string PlacementLabel => Machines.Label(Position);

    public bool IsPlaced => Position != FanPosition.None;

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => $"{Fan.ShortName}, {PlacementLabel}";

    partial void OnPositionChanged(FanPosition value) => _owner.OnPlacementChanged(this);

    private int IndexOf(FanPosition position)
    {
        for (var i = 0; i < _owner.PositionOptions.Count; i++)
        {
            if (_owner.PositionOptions[i] == position) return i;
        }

        return -1;
    }
}
