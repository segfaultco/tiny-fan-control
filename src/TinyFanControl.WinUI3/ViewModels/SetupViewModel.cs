using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Controls;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>A machine kind as the setup's first step offers it.</summary>
public sealed record MachineChoice(MachineKind Kind)
{
    public string Name => Machines.Name(Kind);

    public string Description => Machines.Description(Kind);

    public override string ToString() => Name;
}

/// <summary>A step of the machine setup.</summary>
public enum SetupPage
{
    /// <summary>What kind of computer this is.</summary>
    Machine,

    /// <summary>Looking for the fan's control, on a machine whose fans the service can't control yet.</summary>
    FindControls,

    /// <summary>Where each fan sits.</summary>
    Fans,
}

/// <summary>Fans listed together: those that can be controlled, or those that can only be monitored.</summary>
public sealed partial class FanGroup(bool isMonitorOnly, IEnumerable<FanPlacementViewModel> fans) : List<FanPlacementViewModel>(fans)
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
/// saved until it finishes; closing the setup otherwise leaves the saved profile as it was. A machine whose fans the
/// service can't control, but where it can look for their controls, gets a step for that in between.
/// </summary>
public sealed partial class SetupViewModel : ObservableObject
{
    private readonly MainViewModel _owner;

    /// <summary>Places picked so far by fan id, kept across a change of machine kind where they still fit.</summary>
    private readonly Dictionary<string, FanPlace> _picked;

    /// <summary>True while the list is filled, which picks nothing.</summary>
    private bool _isRebuilding;

    /// <summary>What the last placement did besides placing, e.g. moving a fan off a place that was full.</summary>
    private string _notice = "";

    /// <summary>The open slot under the pointer, named in the hint before it is clicked.</summary>
    private FanPosition _hovered;

    /// <summary>The fans the service reported before a found control was accepted, while its fan is awaited.</summary>
    private HashSet<(string Id, bool Controllable)>? _fansBeforeAccept;

    /// <summary>The fan the accepted control brought, until the list has it.</summary>
    private string? _acceptedFanId;

    /// <summary>The fans seen spinning in this setup: one that stops for a while stays listed.</summary>
    private readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);

    public SetupViewModel(MainViewModel owner, MachineProfile? existing, MachineKind guess)
    {
        _owner = owner;
        Finder = new FanFinderViewModel(owner);
        Finder.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(FanFinderViewModel.SpinningFan)) UpdateModel();
            else if (e.PropertyName is nameof(FanFinderViewModel.TimeLeftText)) RefreshSpinning();
        };
        Discovery = new FanDiscoveryViewModel(owner);
        Discovery.Accepting += () => _fansBeforeAccept = _owner.Service.State.Fans.Select(fan => (fan.Id, fan.IsControllable)).ToHashSet();
        Discovery.Accepted += OnControlAccepted;
        HeaderCheck = new HeaderCheckViewModel(owner);
        IsFirstRun = existing is null && !owner.IsProfileUnread;
        _picked = existing?.Fans.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, FanPlace>(StringComparer.OrdinalIgnoreCase);

        Choices = Machines.All.Select(kind => new MachineChoice(kind)).ToArray();
        Kind = existing?.Kind ?? guess;
        RebuildFans();
        UpdatePages();
    }

    public IReadOnlyList<MachineChoice> Choices { get; }

    /// <summary>
    /// The fans that can be controlled, then those that can only be monitored. One that can be controlled but reads 0 RPM
    /// joins once the check saw it spin: until then it may be a header with nothing on it.
    /// </summary>
    public List<FanPlacementViewModel> Fans { get; } = [];

    /// <summary><see cref="Fans"/>, as the list shows them.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<FanGroup> Groups { get; private set; } = [];

    /// <summary>Looks for the fan's control, on the step that only some machines get.</summary>
    public FanDiscoveryViewModel Discovery { get; }

    /// <summary>Speeds up the fan being placed, to tell which one it is.</summary>
    public FanFinderViewModel Finder { get; }

    /// <summary>Checks the fans that read 0 RPM by itself, once the fans step shows.</summary>
    public HeaderCheckViewModel HeaderCheck { get; }

    /// <summary>True when no profile was saved before: the setup then offers to skip rather than cancel.</summary>
    public bool IsFirstRun { get; }

    [ObservableProperty]
    public partial MachineKind Kind { get; set; }

    /// <summary>The steps this machine gets, in order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepCount), nameof(StepIndex))]
    public partial IReadOnlyList<SetupPage> Pages { get; private set; } = (SetupPage[])[SetupPage.Machine, SetupPage.Fans];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepIndex), nameof(IsLastPage))]
    public partial SetupPage Page { get; set; }

    public int StepCount => Pages.Count;

    /// <summary>Where <see cref="Page"/> is among <see cref="Pages"/>, from 0.</summary>
    public int StepIndex => Math.Max(0, IndexOf(Page));

    /// <summary>Where <paramref name="page"/> is among <see cref="Pages"/>, from 0, or -1 when this machine doesn't get it.</summary>
    public int IndexOf(SetupPage page)
    {
        for (var index = 0; index < Pages.Count; index++)
        {
            if (Pages[index] == page)
                return index;
        }

        return -1;
    }

    public bool IsLastPage => Page == SetupPage.Fans;

    /// <summary>The step after this one, or the same at the last.</summary>
    public SetupPage NextPage => Pages[Math.Min(StepIndex + 1, Pages.Count - 1)];

    /// <summary>The step before this one, or the same at the first.</summary>
    public SetupPage PreviousPage => Pages[Math.Max(StepIndex - 1, 0)];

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

    /// <summary>Raised when placing a fan from its combo box advances selection to the next unplaced fan.</summary>
    public event Action? NextFanSelected;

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

    internal void AdvanceAfterPlacement()
    {
        SelectNext();
        NextFanSelected?.Invoke();
    }

    /// <summary>Makes <paramref name="fan"/> the one being placed and speeds it up, or stops if it is sped up already.</summary>
    /// <remarks>The user comes first: the service ends a check of the fans that read 0 RPM for it, which starts again once the finder is idle.</remarks>
    public void ToggleSpinUp(FanPlacementViewModel fan)
    {
        if (Finder.SpinningFan == fan.Fan)
        {
            Finder.Stop();
            return;
        }

        SelectedFan = fan;
        HeaderCheck.GiveWay();
        Finder.Start(fan.Fan);
    }

    public void SelectFan(string fanId) =>
        SelectedFan = Fans.FirstOrDefault(fan => string.Equals(fan.Fan.Id, fanId, StringComparison.OrdinalIgnoreCase)) ?? SelectedFan;

    /// <summary>
    /// The setup as a profile to save. A fan the check hasn't reached yet keeps the place it had; one it set apart loses it.
    /// </summary>
    public MachineProfile ToProfile()
    {
        var places = Fans.Where(fan => fan.Position != FanPosition.None)
            .ToDictionary(fan => fan.Fan.Id, fan => fan.Place, StringComparer.OrdinalIgnoreCase);
        var state = _owner.Service.State;
        foreach (var fan in _owner.Fans)
        {
            if (Fans.All(listed => listed.Fan != fan) && !IsSetApart(state, fan.Id) &&
                _picked.TryGetValue(fan.Id, out var place) && Machines.Fits(Kind, place.Position))
            {
                places[fan.Id] = place;
            }
        }

        return new(Kind, places);
    }

    /// <summary>Picks up fans that came or went and new readings. Called after every sync of the owner.</summary>
    public void RefreshLive()
    {
        Finder.RefreshLive();
        Discovery.RefreshLive();
        UpdatePages();
        if (Page == SetupPage.Fans) StartHeaderCheck();

        var reported = ReportedFans().Select(fan => (fan.Id, fan.IsControllable));
        if (!reported.SequenceEqual(Fans.Select(fan => (fan.Fan.Id, fan.IsControllable))))
        {
            RebuildFans();
            ShowAcceptedFan();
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

    /// <summary>Stops what the setup runs: the fan sped up to find it, and a search or test of fan controls.</summary>
    public void Leave()
    {
        Finder.Stop();
        Discovery.Leave();
        HeaderCheck.Leave();
    }

    /// <summary>
    /// Whether the setup gets the step that looks for fan controls: when the service can look and reports no fan it can
    /// control. Once offered, the step stays, also after a control was found.
    /// </summary>
    public static bool OffersDiscovery(ControlState state) =>
        state.Discovery is not null && !state.Fans.Any(fan => fan.IsControllable);

    partial void OnPageChanged(SetupPage value)
    {
        Finder.Stop();
        if (value == SetupPage.Fans) StartHeaderCheck();
        else HeaderCheck.Pause();
        UpdateModel();
    }

    /// <summary>
    /// Arriving at the fans checks the ones that read 0 RPM, without a click: the list leaves them out until they spin,
    /// and the finder would only spin each up one by one to find out. It waits while the user finds a fan.
    /// </summary>
    private void StartHeaderCheck()
    {
        if (Finder.IsRunning || !HeaderCheck.IsNeeded()) return;

        HeaderCheck.Start();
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

    /// <summary>
    /// The fans the setup lists, controllable first. A board reports every header its chip has, and an empty one reads
    /// 0 RPM like a fan that stopped: a fan that can be controlled is listed once it was seen spinning, now or in the
    /// check, or has no speed reading to doubt. Monitor-only fans are listed as they are.
    /// </summary>
    private IEnumerable<FanViewModel> ReportedFans()
    {
        var state = _owner.Service.State;
        var doubted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in state.Fans)
        {
            var outcome = HeaderCheckViewModel.OutcomeOf(state, info.Id);
            if (info.Rpm is >= 1f || outcome == HeaderCheckOutcomeDto.Spins) _known.Add(info.Id);
            if (outcome == HeaderCheckOutcomeDto.NoSpeedSignal || (info.Rpm is < 1f && !_known.Contains(info.Id))) doubted.Add(info.Id);
        }

        return _owner.Fans
            .Where(fan => !fan.IsControllable || !doubted.Contains(fan.Id))
            .OrderBy(fan => fan.IsControllable ? 0 : 1);
    }

    /// <summary>A header the check ran at full duty that sent no speed.</summary>
    private static bool IsSetApart(ControlState state, string fanId) =>
        HeaderCheckViewModel.OutcomeOf(state, fanId) == HeaderCheckOutcomeDto.NoSpeedSignal;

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
        var placing = Page == SetupPage.Fans;
        var changed = Fans.Count != ModelFans.Count;
        if (!changed)
        {
            for (var i = 0; i < Fans.Count; i++)
            {
                var fan = Fans[i];
                var existing = ModelFans[i];
                var selected = placing && fan == SelectedFan;
                if (existing.Position != fan.Position ||
                    existing.Slot != fan.Slot ||
                    existing.IsSelected != selected ||
                    !string.Equals(existing.Id, fan.Fan.Id, StringComparison.Ordinal) ||
                    (existing.Rpm > 0) != (fan.Fan.Rpm > 0) ||
                    Math.Abs(existing.Rpm - fan.Fan.Rpm) >= 15)
                {
                    changed = true;
                    break;
                }
            }
        }

        if (changed)
        {
            var next = Fans.Count == 0 ? [] : new ModelFan[Fans.Count];
            for (var i = 0; i < Fans.Count; i++)
            {
                var fan = Fans[i];
                next[i] = new ModelFan(fan.Fan.Id, fan.Position, fan.Slot, fan.Fan.Rpm, placing && fan == SelectedFan);
            }

            ModelFans = next;
        }

        // A new list redraws the model, so only replace it when the open places really change, not on every reading.
        IReadOnlyList<FanPosition> open = placing && SelectedFan is not null ? Machines.Positions(Kind) : [];
        if (!open.SequenceEqual(OpenPositions)) OpenPositions = open;

        Finder.LeadsOn = SelectedFan is { Position: FanPosition.None } && Unplaced().Any(fan => fan.Fan.IsControllable);
        RefreshSpinning();

        var placed = Fans.Count(fan => fan.Position != FanPosition.None);
        PlacedText = Page == SetupPage.FindControls && Fans.Count == 0
            ? "No fans added yet"
            : Machines.PlacedSummary(placed, Fans.Count);
        var hint = SelectedFan switch
        {
            _ when Page == SetupPage.FindControls => Fans.Count == 0 && Discovery.IsTested && Discovery.TestPassed && Discovery.IsHandedBack
                ? "Use this control to add the fan." : "",
            _ when Fans.Count == 0 => "Fans the service reports will show up here.",
            { } fan when placing && _hovered != FanPosition.None => $"Place {fan.Fan.ShortName} here: {Machines.Label(_hovered)}.",
            { Position: FanPosition.None } fan when Finder.SpinningFan is not null => $"Found {fan.Fan.ShortName}? Pick the + where it sits.",
            { Position: FanPosition.None } fan => $"Placing {fan.Fan.ShortName}: pick a + on the model.",
            { } fan => $"{fan.Fan.ShortName}: {fan.PlacementLabel}. Pick a + to move it.",
            _ => "",
        };
        HintText = _notice.Length > 0 && placing ? $"{_notice} {hint}" : hint;
    }

    private void UpdatePages()
    {
        if (Pages.Contains(SetupPage.FindControls) || !OffersDiscovery(_owner.Service.State)) return;

        Pages = (SetupPage[])[SetupPage.Machine, SetupPage.FindControls, SetupPage.Fans];
    }

    /// <summary>A found control was taken: its fan shows up, and the setup moves on to place it.</summary>
    private void OnControlAccepted()
    {
        var before = _fansBeforeAccept ?? [];
        var found = _owner.Service.State.Fans.Where(fan => !before.Contains((fan.Id, fan.IsControllable))).OrderBy(fan => fan.IsControllable ? 0 : 1).FirstOrDefault();
        _fansBeforeAccept = null;
        _acceptedFanId = found?.Id;

        // Its test measured it spinning, so it is listed even while it stands still.
        if (found is not null) _known.Add(found.Id);
        if (!ShowAcceptedFan()) Page = SetupPage.Fans;
    }

    /// <summary>
    /// Picks the fan a found control brought, once the list has it, and moves on to place it. A laptop's or handheld's
    /// one fan starts in the center, which the hint says, so that it shows on the model at once.
    /// </summary>
    /// <returns>False while the list doesn't have it yet.</returns>
    private bool ShowAcceptedFan()
    {
        if (_acceptedFanId is not { } id || Fans.FirstOrDefault(fan => string.Equals(fan.Fan.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } found) return false;

        _acceptedFanId = null;
        SelectedFan = found;
        if (found.Position == FanPosition.None && Machines.Fits(Kind, FanPosition.Center) && Fans.All(fan => fan.Position != FanPosition.Center))
        {
            found.MoveTo(new FanPlace(FanPosition.Center, 0));
            _notice = found.IsControllable ? "Fan control is available." : "Monitoring fan speed.";
        }

        Page = SetupPage.Fans;
        UpdateModel();
        return true;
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
    private FanPosition _openedOn;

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

    /// <summary>A combo box takes the click itself and doesn't select its row.</summary>
    public void OnPositionListOpened()
    {
        _openedOn = Position;
        _owner.SelectedFan = this;
    }

    /// <summary>Placing a fan from its list moves on to the next one to speed up, as placing it on the model does.</summary>
    public void OnPositionListClosed()
    {
        if (!_owner.Finder.IsRunning || !ReferenceEquals(this, _owner.SelectedFan) || !IsPlaced || Position == _openedOn) return;
        _owner.AdvanceAfterPlacement();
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
