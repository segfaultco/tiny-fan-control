using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// One fan curve: live readings from the service plus a local draft of its name, sensor, shape and fans. The draft
/// reaches the service only through <see cref="ApplyCommand"/>. While the draft matches what the service runs, it
/// follows changes made elsewhere (for example from the CLI); once edited, it is kept until applied or reverted.
/// </summary>
public sealed partial class CurveViewModel : ObservableObject
{
    private const double DraftTolerance = 0.001;

    private readonly MainViewModel _owner;

    // Kept, because a refresh would allocate it anew.
    private readonly Func<FanViewModel, bool> _isDegradedHere;
    private CurveInfo _info;
    private bool _batching;
    private bool _draftChangedInBatch;

    // Last values the commands were told about; refreshes only notify when these change.
    private bool _canApply;
    private bool _canAddPoint = true;
    private bool _canRemovePoint;

    public CurveViewModel(MainViewModel owner, CurveInfo info)
    {
        _owner = owner;
        _info = info;
        Id = info.Id;
        _isDegradedHere = fan => fan.IsDegraded && Has(fan);
        Points.CollectionChanged += (_, _) => OnDraftChanged();
        Fans.CollectionChanged += (_, _) => OnFansChanged();
        ResetDraft();
        UpdateFanCount();
    }

    /// <summary>Raised when anything the curve chart draws may have changed.</summary>
    public event EventHandler? CurveChanged;

    public string Id { get; }

    public ObservableCollection<SensorViewModel> Sensors => _owner.Sensors;

    // Live readings. Stored rather than computed so that a refresh notifies only the values that changed.

    [ObservableProperty]
    public partial string SensorTemperatureText { get; private set; } = "";

    [ObservableProperty]
    public partial string TargetText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasTarget { get; private set; }

    /// <summary>The curve's fans that don't run the speed it set them to, each with a warning in the curve's view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDegradedFans), nameof(DegradedSummary))]
    public partial IReadOnlyList<FanViewModel> DegradedFans { get; private set; } = [];

    public bool HasDegradedFans => DegradedFans.Count > 0;

    /// <summary>For lists: how many of the curve's fans don't run the speed it set, e.g. "1 fan doesn't run the speed set"; empty when all do.</summary>
    public string DegradedSummary => HasDegradedFans ? Strings.DegradedCount(DegradedFans.Count) : "";

    /// <summary>Second line in lists: the sensor the curve follows and how many fans it drives.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    /// <summary>The selected sensor's temperature, and where the drafted curve and its hysteresis put the fans.</summary>
    public (double TemperatureC, double Percentage)? OperatingPoint =>
        SelectedSensor?.TemperatureC is { } temperature && Points.Count > 0
            ? (temperature, Hold?.Percentage ?? CurveMath.Evaluate(DraftPoints(), temperature))
            : null;

    /// <summary>
    /// What the hysteresis holds the fans at: as the service runs it or, with unsaved changes, as it would from the
    /// current reading. Null without a reading, or when the fans run the curve in firmware, which has no use for it.
    /// </summary>
    [ObservableProperty]
    public partial HoldBand? Hold { get; private set; }

    /// <summary>False when the fans run the curve in firmware: the hysteresis is the service's alone.</summary>
    [ObservableProperty]
    public partial bool UsesHysteresis { get; private set; } = true;

    /// <summary>What the hysteresis does now, in a sentence; empty without a reading.</summary>
    [ObservableProperty]
    public partial string HoldText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsHolding { get; private set; }

    [ObservableProperty]
    public partial bool IsSpeedingUp { get; private set; }

    [ObservableProperty]
    public partial bool IsSlowingDown { get; private set; }

    // What the chart draws for the fans that follow this curve. Recomputed with the draft and on every refresh.

    /// <summary>The table a fan that runs the curve in firmware is given; null when none does.</summary>
    public CurveOverlay? Overlay { get; private set; }

    /// <summary>Whether the chart draws <see cref="Overlay"/>, which then has a name in its key.</summary>
    [ObservableProperty]
    public partial bool HasOverlay { get; private set; }

    [ObservableProperty]
    public partial string OverlayCaption { get; private set; } = "";

    /// <summary>
    /// The curve as its fans run it, when that leaves one of them nearly stopped while it is hot
    /// (<see cref="CurveMath.IsSlowWhenHot"/>); otherwise null. Stays the same list until it differs.
    /// </summary>
    public IReadOnlyList<CurvePoint>? SlowWhenHotCurve { get; private set; }

    /// <summary>Whether the chart marks <see cref="SlowWhenHotCurve"/>, which <see cref="SlowWhenHotText"/> then puts in words.</summary>
    [ObservableProperty]
    public partial bool IsSlowWhenHot { get; private set; }

    public string SlowWhenHotText =>
        Strings.SlowWhenHot.With(Format.Temperature(CurveMath.HotTemperatureC), Format.Percent(CurveMath.SlowPercentage));

    /// <summary>
    /// The most the fans add, one mark per distinct limit, when every fan the curve drives boosts over its firmware;
    /// otherwise empty.
    /// </summary>
    public IReadOnlyList<BoostLimit> BoostLimits { get; private set; } = [];

    // Draft.

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Icon))]
    public partial SensorViewModel? SelectedSensor { get; set; }

    /// <summary>The curve looks like what it follows: a CPU curve shows a chip.</summary>
    public DeviceIconKind Icon => SelectedSensor?.Icon ?? DeviceIconKind.Thermometer;

    /// <summary>The fans the drafted curve drives.</summary>
    public ObservableCollection<FanViewModel> Fans { get; } = [];

    [ObservableProperty]
    public partial bool HasNoFans { get; private set; }

    public ObservableCollection<CurvePointViewModel> Points { get; } = [];

    /// <summary>
    /// For the tray flyout: the sensor and the fans the service runs the curve with, as it runs it, whatever the draft
    /// says, each with what it read over the last 30 s.
    /// </summary>
    public ObservableCollection<TraceLaneViewModel> Lanes { get; } = [];

    /// <summary>The preset the drafted points match, or "Custom" once they've been edited.</summary>
    [ObservableProperty]
    public partial string PresetName { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPoint), nameof(HasNoSelectedPoint))]
    public partial CurvePointViewModel? SelectedPoint { get; set; }

    public bool HasSelectedPoint => SelectedPoint is not null;

    public bool HasNoSelectedPoint => SelectedPoint is null;

    /// <summary>
    /// Editable proxy for the selected point, in whole degrees of the user's unit; NaN (an empty box) when nothing is
    /// selected.
    /// </summary>
    public double SelectedPointTemperature
    {
        get => SelectedPoint is { } point ? Math.Round(Temperatures.ToShown(point.TemperatureC)) : double.NaN;
        set
        {
            // The box hands back what it was given, which is rounded; taking that for an edit would move the point.
            if (SelectedPoint is not { } point || double.IsNaN(value) || value == SelectedPointTemperature) return;

            MovePoint(point, Temperatures.FromShown(value), point.Percentage);

            // The point may have stopped short of it, or not moved at all.
            OnPropertyChanged();
        }
    }

    /// <inheritdoc cref="SelectedPointTemperature"/>
    public double SelectedPointPercentage
    {
        get => SelectedPoint?.Percentage ?? double.NaN;
        set
        {
            if (SelectedPoint is not { } point || double.IsNaN(value) || value == point.Percentage) return;

            MovePoint(point, point.TemperatureC, value);

            // Rounded, it may be what it was: the box still shows what was typed.
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hysteresis))]
    public partial double HysteresisC { get; set; }

    /// <summary>Editable proxy for the hysteresis, to a tenth of a degree of the user's unit.</summary>
    public double Hysteresis
    {
        get => Math.Round(Temperatures.SpanToShown(HysteresisC), 1);
        set
        {
            if (value == Hysteresis) return;

            // An emptied NumberBox reports NaN.
            HysteresisC = double.IsNaN(value)
                ? _info.Curve.HysteresisC
                : Math.Clamp(Temperatures.SpanFromShown(value), 0, CurveMath.MaxHysteresisC);
            OnPropertyChanged();
        }
    }

    public string TemperatureSymbol => Temperatures.Symbol;

    public string PointTemperatureName => Strings.PointTemperatureName.With(Temperatures.Symbol);

    public string HysteresisHeader => Strings.HysteresisHeader.With(Temperatures.Symbol);

    [ObservableProperty]
    public partial double ProbeIntervalMs { get; set; }

    /// <remarks>Apply's enabled state follows through <see cref="UpdateCommandStates"/>.</remarks>
    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    /// <summary>True for a moment after Apply succeeds, so the editor can confirm the change is running.</summary>
    [ObservableProperty]
    public partial bool JustApplied { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    /// <summary>Fans this curve could take on: every controllable fan not already in the draft.</summary>
    public IEnumerable<FanViewModel> AvailableFans() =>
        _owner.Fans.Where(fan => fan.IsControllable && !Fans.Contains(fan));

    public void AddFan(FanViewModel fan)
    {
        if (fan.IsControllable && !Fans.Contains(fan)) Fans.Add(fan);
    }

    public void RemoveFan(FanViewModel fan) => Fans.Remove(fan);

    public void Rename(string name)
    {
        name = name.Trim();
        if (name.Length > 0) Name = name.Length <= FanCurve.MaxNameLength ? name : name[..FanCurve.MaxNameLength];
    }

    /// <summary>Moves a point, rounded to whole units as shown and kept between its neighbours.</summary>
    public void MovePoint(CurvePointViewModel point, double temperatureC, double percentage)
    {
        var index = Points.IndexOf(point);
        if (index < 0) return;

        // Changing only the speed leaves a temperature set in the other unit alone.
        var (min, max) = TemperatureRange(index);
        if (temperatureC != point.TemperatureC) point.TemperatureC = Math.Clamp(Temperatures.Snap(temperatureC), min, max);
        point.Percentage = Math.Clamp(Math.Round(percentage), 0, 100);
    }

    /// <summary>
    /// Adds a point unless the curve is full, or it would sit closer than <see cref="CurveMath.MinimumGapC"/> to another one.
    /// </summary>
    public bool AddPointAt(double temperatureC, double percentage)
    {
        if (!CanAddPoint()) return false;

        temperatureC = Temperatures.Snap(Math.Clamp(temperatureC, CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC));
        var index = Points.Count(point => point.TemperatureC < temperatureC);
        if (index > 0 && temperatureC - Points[index - 1].TemperatureC < CurveMath.MinimumGapC) return false;
        if (index < Points.Count && Points[index].TemperatureC - temperatureC < CurveMath.MinimumGapC) return false;

        var point = CreatePoint(temperatureC, Math.Clamp(Math.Round(percentage), 0, 100));
        Points.Insert(index, point);
        SelectedPoint = point;
        return true;
    }

    public void ApplyPreset(CurvePreset preset)
    {
        _batching = true;
        try
        {
            ReplacePoints(preset.Points);
            SelectedPoint = null;
        }
        finally
        {
            _batching = false;
        }

        OnDraftChanged();
    }

    /// <summary>Sets the hysteresis to the nearest step, as dragging it does.</summary>
    public void DragHysteresis(double hysteresisC) =>
        HysteresisC = Math.Clamp(Math.Round(hysteresisC / HoldBand.StepC) * HoldBand.StepC, 0, CurveMath.MaxHysteresisC);

    /// <summary>The draft as the service will receive it.</summary>
    internal FanCurve DraftCurve() => new(
        Name,
        SelectedSensor?.Id ?? "",
        Fans.Select(fan => fan.Id).ToArray(),
        DraftPoints(),
        (float)HysteresisC,
        (int)ProbeIntervalMs);

    private bool CanAddPoint() => Points.Count < FanCurve.MaxPoints;

    /// <summary>Adds a point in the middle of the widest temperature gap, on the current curve.</summary>
    [RelayCommand(CanExecute = nameof(CanAddPoint))]
    private void AddPoint()
    {
        var edges = new List<double> { CurveMath.MinTemperatureC };
        edges.AddRange(Points.Select(point => point.TemperatureC));
        edges.Add(CurveMath.MaxTemperatureC);

        var widest = 0;
        for (var i = 1; i < edges.Count - 1; i++)
        {
            if (edges[i + 1] - edges[i] > edges[widest + 1] - edges[widest]) widest = i;
        }

        var temperature = (edges[widest] + edges[widest + 1]) / 2;
        AddPointAt(temperature, CurveMath.Evaluate(DraftPoints(), temperature));
    }

    private bool CanRemovePoint() => SelectedPoint is not null && Points.Count > 1;

    [RelayCommand(CanExecute = nameof(CanRemovePoint))]
    private void RemovePoint()
    {
        if (SelectedPoint is not { } point) return;

        var index = Points.IndexOf(point);
        point.PropertyChanged -= OnPointPropertyChanged;
        Points.RemoveAt(index);
        SelectedPoint = Points.Count > 0 ? Points[Math.Min(index, Points.Count - 1)] : null;
    }

    private bool CanApply() =>
        IsDirty &&
        _owner.IsConnected &&
        SelectedSensor is not null &&
        Points.Count > 0 &&
        !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        ErrorMessage = null;
        try
        {
            await _owner.Service.SaveCurveAsync(Id, DraftCurve());

            // Take the service's answer now rather than when its Changed event is dispatched, then adopt it.
            _owner.Sync();
            ResetDraft();
            _ = ConfirmAppliedAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private const int AppliedConfirmationMs = 2400;
    private int _appliedCount;

    /// <summary>
    /// Shows the confirmation, then hides it unless another Apply came since. Not awaited by Apply, so the command
    /// is free again at once.
    /// </summary>
    private async Task ConfirmAppliedAsync()
    {
        var count = ++_appliedCount;
        JustApplied = true;
        await Task.Delay(AppliedConfirmationMs);
        if (count == _appliedCount) JustApplied = false;
    }

    private bool _revealPending;

    /// <summary>Asks the chart to play the curve's first appearance the next time it draws it.</summary>
    internal void RequestReveal() => _revealPending = true;

    /// <summary>True once after <see cref="RequestReveal"/>, for the chart that plays it.</summary>
    public bool TakeReveal()
    {
        var pending = _revealPending;
        _revealPending = false;
        return pending;
    }

    [RelayCommand]
    private void Revert()
    {
        ErrorMessage = null;
        ResetDraft();
    }

    internal void Update(CurveInfo info)
    {
        var wasDirty = IsDirty;
        _info = info;

        if (wasDirty)
        {
            // The kept draft is unchanged; only whether it still differs from the applied curve can change.
            RefreshDraftState();
        }
        else
        {
            ResetDraft();
        }
    }

    /// <summary>Blanks the readings once the service stops answering.</summary>
    internal void MarkStale()
    {
        _info = _info with { TargetPercentage = null, TargetTemperatureC = null };
    }

    /// <summary>
    /// Re-reads values that change on every refresh, including sensor temperatures and connection state. Only the
    /// values that differ from what is shown raise notifications.
    /// </summary>
    internal void RefreshLive()
    {
        SensorTemperatureText = Format.Temperature(SelectedSensor?.TemperatureC);
        TargetText = Format.Percent(_info.TargetPercentage);
        HasTarget = _info.TargetPercentage is not null;
        UpdateCommandStates();
        DegradedFans = MainViewModel.FansWhere(Fans, _isDegradedHere, DegradedFans);
        if (_owner.IsTrayFlyoutOpen) UpdateLanes();
        RefreshChart();
    }

    /// <summary>Catches up with what changed while this curve was not on screen, if it is now.</summary>
    internal void RefreshChartIfNeeded()
    {
        if (_chartStale) RefreshChart();
    }

    /// <summary>A refresh updates only the chart on screen; the others catch up when they are.</summary>
    private void RefreshChart()
    {
        if (_owner.IsWindowShown && !_owner.IsSetupOpen && ReferenceEquals(this, _owner.SelectedCurve)) UpdateChart();
        else _chartStale = true;
    }

    private int _draftVersion;
    private int _overlayDraftVersion = -1;
    private int _overlayFansHash;
    private bool _chartStale = true;
    private (int DraftVersion, float? ReadingC, HoldBand? Hold, CurveOverlay? Overlay, IReadOnlyList<CurvePoint>? SlowWhenHot, TemperatureUnit Unit) _lastChartState;

    private void UpdateChart()
    {
        _chartStale = false;
        UpdateHold();

        var fansHash = ComputeFansControlHash();
        if (_overlayDraftVersion != _draftVersion || _overlayFansHash != fansHash)
        {
            _overlayDraftVersion = _draftVersion;
            _overlayFansHash = fansHash;
            Overlay = OverlaidFan() is { Control: { } control } ? CurveOverlay.FirmwareTable(DraftPoints(), control) : null;
            HasOverlay = Overlay is not null;
            OverlayCaption = Overlay?.Caption ?? "";
            BoostLimits = ComputeBoostLimits();

            // Kept while it is the same, or the chart would draw it again for a new name or a new snapshot's fans.
            var slow = FindSlowWhenHotCurve();
            if (slow is null || SlowWhenHotCurve?.SequenceEqual(slow) != true) SlowWhenHotCurve = slow;
            IsSlowWhenHot = slow is not null;
        }

        var nextState = (_draftVersion, SelectedSensor?.TemperatureC, Hold, Overlay, SlowWhenHotCurve, Temperatures.Unit);
        if (nextState == _lastChartState) return;

        _lastChartState = nextState;
        CurveChanged?.Invoke(this, EventArgs.Empty);
    }

    private int ComputeFansControlHash()
    {
        var hash = new HashCode();
        hash.Add(Fans.Count);
        for (var i = 0; i < Fans.Count; i++)
        {
            var fan = Fans[i];
            hash.Add(fan.Id, StringComparer.OrdinalIgnoreCase);
            hash.Add(Follows(fan));
            hash.Add(fan.Control);
        }

        return hash.ToHashCode();
    }

    /// <summary>Shows temperatures in the unit the user switched to. The draft stays as it is.</summary>
    internal void RefreshUnit()
    {
        SensorTemperatureText = Format.Temperature(SelectedSensor?.TemperatureC);
        OnPropertyChanged(nameof(SelectedPointTemperature));
        OnPropertyChanged(nameof(Hysteresis));
        OnPropertyChanged(nameof(TemperatureSymbol));
        OnPropertyChanged(nameof(PointTemperatureName));
        OnPropertyChanged(nameof(HysteresisHeader));
        OnPropertyChanged(nameof(SlowWhenHotText));
        if (_owner.IsTrayFlyoutOpen) UpdateLanes();
        RefreshChart();
    }

    /// <summary>Tells the Apply, Add and Remove buttons to re-query only when their answer changes.</summary>
    private void UpdateCommandStates()
    {
        var canApply = CanApply();
        if (canApply != _canApply)
        {
            _canApply = canApply;
            ApplyCommand.NotifyCanExecuteChanged();
        }

        var canAddPoint = CanAddPoint();
        if (canAddPoint != _canAddPoint)
        {
            _canAddPoint = canAddPoint;
            AddPointCommand.NotifyCanExecuteChanged();
        }

        var canRemovePoint = CanRemovePoint();
        if (canRemovePoint != _canRemovePoint)
        {
            _canRemovePoint = canRemovePoint;
            RemovePointCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnNameChanged(string value) => OnDraftChanged();

    // A new edit makes the last confirmation stale.
    partial void OnIsDirtyChanged(bool value)
    {
        if (value) JustApplied = false;
    }

    partial void OnSelectedSensorChanged(SensorViewModel? value)
    {
        SensorTemperatureText = Format.Temperature(value?.TemperatureC);
        UpdateSummary();
        OnDraftChanged();
    }

    partial void OnHysteresisCChanged(double value) => OnDraftChanged();

    partial void OnProbeIntervalMsChanged(double value)
    {
        // An emptied NumberBox reports NaN.
        if (double.IsNaN(value))
        {
            ProbeIntervalMs = _info.Curve.ProbeIntervalMs;
            return;
        }

        OnDraftChanged();
    }

    partial void OnSelectedPointChanged(CurvePointViewModel? value)
    {
        NotifySelectedPoint();
        UpdateCommandStates();
        CurveChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnFansChanged()
    {
        UpdateFanCount();
        OnDraftChanged();
    }

    private void UpdateFanCount()
    {
        HasNoFans = Fans.Count == 0;
        UpdateSummary();
    }

    private void UpdateSummary() => Summary = $"{SelectedSensor?.ShortName ?? Strings.NoSensor} · {(Fans.Count == 0 ? Strings.NoFans : Strings.FanCount(Fans.Count))}";

    /// <summary>Follows the applied curve's sensor and fans, keeping each lane that stays, in the curve's order.</summary>
    internal void UpdateLanes()
    {
        var devices = new List<ObservableObject>(_info.Curve.FanIds.Count + 1);
        if (_owner.FindSensor(_info.Curve.SensorId) is { } sensor) devices.Add(sensor);
        foreach (var fanId in _info.Curve.FanIds)
        {
            if (_owner.FindFan(fanId) is { } fan) devices.Add(fan);
        }

        MainViewModel.SyncById(
            Lanes,
            devices,
            static lane => lane.DeviceId,
            TraceLaneViewModel.IdOf,
            static device =>
            {
                var lane = new TraceLaneViewModel(TraceLaneViewModel.IdOf(device));
                lane.Show(device);
                return lane;
            },
            static (lane, device) => lane.Show(device));
    }

    private void ResetDraft()
    {
        _batching = true;
        _draftChangedInBatch = false;
        try
        {
            var curve = _info.Curve;
            Name = curve.Name;
            SelectedSensor = _owner.FindSensor(curve.SensorId);
            HysteresisC = curve.HysteresisC;
            ProbeIntervalMs = curve.ProbeIntervalMs;

            // Rebuilding identical lists would reset them, and any box being typed in, on every refresh.
            if (!SamePoints(curve.Points)) ReplacePoints(curve.Points);
            if (!SameFans(curve.FanIds)) ReplaceFans(curve.FanIds);
        }
        finally
        {
            _batching = false;
        }

        // Every refresh of an unedited curve resets its draft; usually to what it already was.
        if (_draftChangedInBatch)
        {
            OnDraftChanged();
        }
        else if (IsDirty)
        {
            RefreshDraftState();
        }
    }

    private void OnDraftChanged()
    {
        if (_batching)
        {
            _draftChangedInBatch = true;
            return;
        }

        _draftVersion++;
        PresetName = CurvePresets.Match(DraftPoints())?.Name ?? Strings.PresetCustom;
        RefreshDraftState();
        UpdateChart();
    }

    /// <summary>The applied curve can change without the draft changing, so this runs on every reset.</summary>
    private void RefreshDraftState()
    {
        var applied = _info.Curve;
        IsDirty = !string.Equals(Name, applied.Name, StringComparison.Ordinal) ||
                  SelectedSensor?.Id != applied.SensorId ||
                  Math.Abs(HysteresisC - applied.HysteresisC) > DraftTolerance ||
                  Math.Abs(ProbeIntervalMs - applied.ProbeIntervalMs) > DraftTolerance ||
                  !SamePoints(applied.Points) ||
                  !SameFans(applied.FanIds);
        UpdateCommandStates();
    }

    // Runs on every refresh, so no LINQ.
    private bool SamePoints(IReadOnlyList<CurvePoint> points)
    {
        if (points.Count != Points.Count) return false;

        for (var i = 0; i < points.Count; i++)
        {
            if (Math.Abs(points[i].TemperatureC - Points[i].TemperatureC) >= DraftTolerance ||
                Math.Abs(points[i].Percentage - Points[i].Percentage) >= DraftTolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Order doesn't matter: a fan is either driven by the curve or not.</summary>
    private bool SameFans(IReadOnlyList<string> fanIds)
    {
        if (fanIds.Count != Fans.Count) return false;

        foreach (var fan in Fans)
        {
            var found = false;
            for (var i = 0; i < fanIds.Count && !found; i++)
            {
                found = string.Equals(fanIds[i], fan.Id, StringComparison.OrdinalIgnoreCase);
            }

            if (!found) return false;
        }

        return true;
    }

    private void ReplaceFans(IReadOnlyList<string> fanIds)
    {
        Fans.Clear();
        foreach (var fanId in fanIds)
        {
            // A fan the service no longer reports drops out of the draft; applying then forgets it.
            if (_owner.FindFan(fanId) is { } fan) Fans.Add(fan);
        }
    }

    private void ReplacePoints(IEnumerable<CurvePoint> points)
    {
        var selectedIndex = SelectedPoint is null ? -1 : Points.IndexOf(SelectedPoint);

        foreach (var point in Points)
        {
            point.PropertyChanged -= OnPointPropertyChanged;
        }

        Points.Clear();
        foreach (var point in points.OrderBy(point => point.TemperatureC))
        {
            Points.Add(CreatePoint(point.TemperatureC, point.Percentage));
        }

        SelectedPoint = selectedIndex >= 0 && selectedIndex < Points.Count ? Points[selectedIndex] : null;
    }

    private CurvePointViewModel CreatePoint(double temperatureC, double percentage)
    {
        var point = new CurvePointViewModel(temperatureC, percentage);
        point.PropertyChanged += OnPointPropertyChanged;
        return point;
    }

    private void OnPointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Only the values matter; the display strings derived from them follow.
        if (e.PropertyName is not (nameof(CurvePointViewModel.TemperatureC) or nameof(CurvePointViewModel.Percentage))) return;

        // A neighbour moving changes how far the selected point may go, so refresh it for any point.
        NotifySelectedPoint();
        OnDraftChanged();
    }

    private void NotifySelectedPoint()
    {
        OnPropertyChanged(nameof(SelectedPointTemperature));
        OnPropertyChanged(nameof(SelectedPointPercentage));
    }

    private (double Min, double Max) TemperatureRange(int index)
    {
        var min = index > 0 ? Points[index - 1].TemperatureC + CurveMath.MinimumGapC : CurveMath.MinTemperatureC;
        var max = index < Points.Count - 1 ? Points[index + 1].TemperatureC - CurveMath.MinimumGapC : CurveMath.MaxTemperatureC;
        return min <= max ? (min, max) : (Points[index].TemperatureC, Points[index].TemperatureC);
    }

    /// <summary>The drafted points as the service will receive them.</summary>
    internal CurvePoint[] DraftPoints() => Points.Select(point => point.ToModel()).ToArray();

    private void UpdateHold()
    {
        UsesHysteresis = !AllFollowing(ControlKindDto.FirmwareCurve);
        Hold = ComputeHold();

        var state = Hold?.State;
        IsHolding = state == HoldState.Holding;
        IsSpeedingUp = state == HoldState.SpeedingUp;
        IsSlowingDown = state == HoldState.SlowingDown;
        HoldText = DescribeHold(Hold);
    }

    private HoldBand? ComputeHold()
    {
        if (SelectedSensor?.TemperatureC is not { } reading || Points.Count == 0 || !UsesHysteresis) return null;

        // Applying starts the curve over, so a draft holds from the reading it is applied at.
        var center = IsDirty ? reading : _info.TargetTemperatureC ?? reading;
        return HoldBand.Create(DraftPoints(), center, HysteresisC, reading);
    }

    private string DescribeHold(HoldBand? hold)
    {
        if (hold is null)
        {
            return UsesHysteresis ? "" : Strings.HoldInFirmware;
        }

        return hold.State switch
        {
            HoldState.Off => Strings.HoldOff,
            HoldState.SpeedingUp => Strings.SpeedingUp.With(Format.Percent(hold.NextPercentage)),
            HoldState.SlowingDown => Strings.SlowingDown.With(Format.Percent(hold.NextPercentage)),
            _ => (IsDirty ? Strings.WouldHold : Strings.Holding).With(Format.Percent(hold.Percentage), Format.Degrees(hold.LowC), Format.PreciseTemperature(hold.HighC)),
        };
    }

    /// <summary>Why the chart draws <see cref="Overlay"/>, and when; null when it draws none.</summary>
    public (string Reason, string When)? ExplainOverlay()
    {
        if (OverlaidFan() is not { Control: { } control } fan) return null;

        var reason = Strings.OverlayReason.With(fan.ShortName, control.FirmwareTemperaturesC.Count);
        var when = Strings.OverlayWhen;

        // Another fan that doesn't run the curve as drawn. Boost fans count, though the chart draws no overlay for them.
        if (Fans.Any(other => other != fan && Follows(other) && other.Control is { Kind: not ControlKindDto.Duty }))
        {
            when += " " + Strings.OverlayOthers.With(fan.ShortName);
        }

        return (reason, when);
    }

    /// <summary>
    /// The fan whose firmware table the chart draws over the matrix: the first that runs the curve in firmware. Null when
    /// none does. Level fans get no overlay: the chart shows the curve they are asked to follow.
    /// </summary>
    private FanViewModel? OverlaidFan()
    {
        foreach (var fan in Fans)
        {
            if (Follows(fan) && fan.Control?.Kind == ControlKindDto.FirmwareCurve) return fan;
        }

        return null;
    }

    /// <summary>
    /// What <see cref="SlowWhenHotCurve"/> holds. A boost adds to the firmware's own cooling, so a boost fan is never slow
    /// for its curve, nor is a level fan that has no level that low. Firmware raises a low curve to the least it allows.
    /// </summary>
    private CurvePoint[]? FindSlowWhenHotCurve()
    {
        var points = DraftPoints();
        CurvePoint[]? table = null;
        foreach (var fan in Fans)
        {
            if (!Follows(fan)) continue;

            switch (fan.Control)
            {
                case { Kind: ControlKindDto.Duty }:
                case { Kind: ControlKindDto.Levels, Levels: [{ Percent: < (float)CurveMath.SlowPercentage }, ..] }:
                    if (CurveMath.IsSlowWhenHot(points)) return points;
                    break;
                case { Kind: ControlKindDto.FirmwareCurve } firmware when table is null:
                    var percentages = CurveMath.Resample(points, firmware);
                    var steps = percentages.Select((percentage, i) => new CurvePoint(firmware.FirmwareTemperaturesC[i], percentage)).ToArray();
                    if (CurveMath.IsSlowWhenHot(steps)) table = steps;
                    break;
            }
        }

        return table;
    }

    /// <summary>Whether the service has the fan on this curve, not just the draft.</summary>
    internal bool Has(FanViewModel fan) => string.Equals(fan.CurveId, Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the draft drives the fan once applied: a fan on Auto follows a curve it joins.</summary>
    private bool Follows(FanViewModel fan) => !fan.IsAuto || !Has(fan);

    /// <summary>True when fans are left to the curve and every one of them runs it with <paramref name="kind"/>.</summary>
    private bool AllFollowing(ControlKindDto kind)
    {
        var any = false;
        foreach (var fan in Fans)
        {
            if (!Follows(fan)) continue;
            if (fan.Control?.Kind != kind) return false;
            any = true;
        }

        return any;
    }

    /// <summary>
    /// One mark per distinct limit, lowest first, when every fan the curve drives boosts over auto; otherwise none.
    /// Fans that share one limit get a plain "Limit" label; different limits name the fans each one caps.
    /// </summary>
    private BoostLimit[] ComputeBoostLimits()
    {
        if (!AllFollowing(ControlKindDto.Boost)) return [];

        var fansByLimit = new SortedDictionary<double, List<string>>();
        foreach (var fan in Fans)
        {
            if (!Follows(fan) || fan.Control is not { } control) continue;

            if (!fansByLimit.TryGetValue(control.MaxPercent, out var names))
            {
                fansByLimit[control.MaxPercent] = names = [];
            }

            names.Add(fan.ShortName);
        }

        return fansByLimit.Count == 1
            ? fansByLimit.Select(limit => new BoostLimit(limit.Key, Strings.BoostLimit.With(limit.Key))).ToArray()
            : fansByLimit.Select(limit => new BoostLimit(limit.Key, $"{string.Join(", ", limit.Value)} +{limit.Key:0}%")).ToArray();
    }
}
