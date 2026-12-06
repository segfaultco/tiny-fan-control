using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FanControl.Ipc;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// One fan curve: live readings from the service plus a local draft of its name, sensor, shape and fans. The draft
/// reaches the service only through <see cref="ApplyCommand"/>. While the draft matches what the service runs, it
/// follows changes made elsewhere (for example from the CLI); once edited, it is kept until applied or reverted.
/// </summary>
public sealed partial class CurveViewModel : ObservableObject
{
    private const double DraftTolerance = 0.001;

    private readonly MainViewModel _owner;
    private CurveInfo _info;
    private bool _batching;
    private bool _draftChangedInBatch;

    // Last values the commands and the chart were told about; refreshes only notify when these change.
    private bool _canApply;
    private bool _canRemovePoint;
    private float? _chartTemperatureC;

    public CurveViewModel(MainViewModel owner, CurveInfo info)
    {
        _owner = owner;
        _info = info;
        Id = info.Id;
        Points.CollectionChanged += (_, _) => OnDraftChanged();
        Fans.CollectionChanged += (_, _) => OnFansChanged();
        ResetDraft();
        UpdateFanCount();
    }

    /// <summary>Raised when anything the curve chart draws changes.</summary>
    public event EventHandler? CurveChanged;

    public string Id { get; }

    public ObservableCollection<SensorViewModel> Sensors => _owner.Sensors;

    // Live readings. Stored rather than computed so that a refresh notifies only the values that changed.

    [ObservableProperty]
    public partial string SensorTemperatureText { get; private set; } = "";

    [ObservableProperty]
    public partial string TargetText { get; private set; } = "";

    [ObservableProperty]
    public partial double TargetValue { get; private set; }

    [ObservableProperty]
    public partial bool HasTarget { get; private set; }

    /// <summary>Second line in lists: the sensor the curve follows and how many fans it drives.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    /// <summary>Where the drafted curve puts the fans at the selected sensor's current temperature.</summary>
    public (double TemperatureC, double Percentage)? OperatingPoint =>
        SelectedSensor?.TemperatureC is { } temperature && Points.Count > 0
            ? (temperature, CurveMath.Evaluate(DraftPoints(), temperature))
            : null;

    // What the chart draws for the fans that follow this curve. Recomputed with the draft and on every refresh.

    /// <summary>How a fan that doesn't run the curve as drawn follows it; null when none needs one.</summary>
    public CurveOverlay? Overlay { get; private set; }

    /// <summary>"Boost over auto" when every fan the curve drives boosts over its firmware; otherwise null.</summary>
    public string? YAxisTitle { get; private set; }

    /// <summary>The most the boost fans add, one mark per distinct limit; empty unless <see cref="YAxisTitle"/> is set.</summary>
    public IReadOnlyList<BoostLimit> BoostLimits { get; private set; } = [];

    // Draft.

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SensorShortName), nameof(SensorHardwareName), nameof(Icon))]
    public partial SensorViewModel? SelectedSensor { get; set; }

    public string SensorShortName => SelectedSensor?.ShortName ?? "No sensor";

    public string SensorHardwareName => SelectedSensor?.HardwareName ?? "";

    /// <summary>The curve looks like what it follows: a CPU curve shows a chip.</summary>
    public DeviceIconKind Icon => SelectedSensor?.Icon ?? DeviceIconKind.Thermometer;

    /// <summary>The fans the drafted curve drives.</summary>
    public ObservableCollection<FanViewModel> Fans { get; } = [];

    [ObservableProperty]
    public partial bool HasNoFans { get; private set; }

    public ObservableCollection<CurvePointViewModel> Points { get; } = [];

    /// <summary>The preset the drafted points match, or "Custom" once they've been edited.</summary>
    [ObservableProperty]
    public partial string PresetName { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPoint))]
    public partial CurvePointViewModel? SelectedPoint { get; set; }

    public bool HasSelectedPoint => SelectedPoint is not null;

    /// <summary>Editable proxy for the selected point; NaN (an empty box) when nothing is selected.</summary>
    public double SelectedPointTemperature
    {
        get => SelectedPoint?.TemperatureC ?? double.NaN;
        set
        {
            if (SelectedPoint is { } point && !double.IsNaN(value)) MovePoint(point, value, point.Percentage);
        }
    }

    /// <inheritdoc cref="SelectedPointTemperature"/>
    public double SelectedPointPercentage
    {
        get => SelectedPoint?.Percentage ?? double.NaN;
        set
        {
            if (SelectedPoint is { } point && !double.IsNaN(value)) MovePoint(point, point.TemperatureC, value);
        }
    }

    [ObservableProperty]
    public partial double HysteresisC { get; set; }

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

    /// <summary>Moves a point, rounded to whole units and kept between its neighbours.</summary>
    public void MovePoint(CurvePointViewModel point, double temperatureC, double percentage)
    {
        var index = Points.IndexOf(point);
        if (index < 0) return;

        var (min, max) = TemperatureRange(index);
        point.TemperatureC = Math.Clamp(Math.Round(temperatureC), min, max);
        point.Percentage = Math.Clamp(Math.Round(percentage), 0, 100);
    }

    /// <summary>Adds a point unless it would sit closer than <see cref="CurveMath.MinimumGapC"/> to another one.</summary>
    public bool AddPointAt(double temperatureC, double percentage)
    {
        temperatureC = Math.Round(Math.Clamp(temperatureC, CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC));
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

    /// <summary>The draft as the service will receive it.</summary>
    internal FanCurve DraftCurve() => new(
        Name,
        SelectedSensor?.Id ?? "",
        Fans.Select(fan => fan.Id).ToArray(),
        DraftPoints(),
        (float)HysteresisC,
        (int)ProbeIntervalMs);

    /// <summary>Adds a point in the middle of the widest temperature gap, on the current curve.</summary>
    [RelayCommand]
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

        var temperature = Math.Round((edges[widest] + edges[widest + 1]) / 2);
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
            ErrorMessage = FanControlService.Describe(ex);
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
        _info = _info with { TargetPercentage = null };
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
        TargetValue = _info.TargetPercentage ?? 0;
        UpdateCommandStates();

        // The chart's "now" marker follows the selected sensor, and its overlay follows the fans' modes and controls.
        var temperature = SelectedSensor?.TemperatureC;
        var overlayChanged = UpdateOverlay();
        if (temperature != _chartTemperatureC || overlayChanged)
        {
            _chartTemperatureC = temperature;
            CurveChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Tells Apply and Remove buttons to re-query only when their answer changes.</summary>
    private void UpdateCommandStates()
    {
        var canApply = CanApply();
        if (canApply != _canApply)
        {
            _canApply = canApply;
            ApplyCommand.NotifyCanExecuteChanged();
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
        _chartTemperatureC = value?.TemperatureC;
        UpdateSummary();
        OnDraftChanged();
    }

    partial void OnHysteresisCChanged(double value)
    {
        // An emptied NumberBox reports NaN.
        if (double.IsNaN(value))
        {
            HysteresisC = _info.Curve.HysteresisC;
            return;
        }

        OnDraftChanged();
    }

    partial void OnProbeIntervalMsChanged(double value)
    {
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

    private void UpdateSummary() => Summary = $"{SensorShortName} · {(Fans.Count == 0 ? "No fans" : Format.Count(Fans.Count, "fan"))}";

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
        else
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

        PresetName = CurvePresets.Match(DraftPoints())?.Name ?? CurvePresets.CustomName;
        UpdateOverlay();
        RefreshDraftState();
        CurveChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The applied curve can change without the draft changing, so this runs on every reset.</summary>
    private void RefreshDraftState()
    {
        IsDirty = ComputeIsDirty();
        UpdateCommandStates();
    }

    private bool ComputeIsDirty()
    {
        var applied = _info.Curve;
        return !string.Equals(Name, applied.Name, StringComparison.Ordinal) ||
               SelectedSensor?.Id != applied.SensorId ||
               Math.Abs(HysteresisC - applied.HysteresisC) > DraftTolerance ||
               Math.Abs(ProbeIntervalMs - applied.ProbeIntervalMs) > DraftTolerance ||
               !SamePoints(applied.Points) ||
               !SameFans(applied.FanIds);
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

    /// <summary>Recomputes what the chart draws for the fans; true when it differs from what it drew before.</summary>
    private bool UpdateOverlay()
    {
        var overlay = ComputeOverlay();
        var limits = ComputeBoostLimits();
        var title = limits is null ? null : "Boost over auto";
        limits ??= [];
        var changed = title != YAxisTitle || !limits.SequenceEqual(BoostLimits) || !SameOverlay(overlay, Overlay);

        Overlay = overlay;
        YAxisTitle = title;
        BoostLimits = limits;
        return changed;
    }

    /// <summary>
    /// What the chart draws over the matrix: the first fan that follows the curve other than as drawn, a firmware
    /// table in preference to levels. Null when every fan runs the curve as drawn or is left to its firmware.
    /// </summary>
    private CurveOverlay? ComputeOverlay()
    {
        var fan = FirstFollowing(ControlKindDto.FirmwareCurve) ?? FirstFollowing(ControlKindDto.Levels);
        if (fan is not { Control: { } control }) return null;

        var others = FollowingCount() - 1;
        var more = others > 0 ? $" · +{others} more" : "";
        var points = DraftPoints();

        return control.Kind == ControlKindDto.FirmwareCurve
            ? new CurveOverlay(
                CurveOverlayKind.FirmwareTable,
                $"{fan.ShortName} runs this table in its firmware{more}",
                FirmwareTable(points, control))
            : new CurveOverlay(
                CurveOverlayKind.Levels,
                $"{fan.ShortName} runs {Format.Count(control.Levels.Count, "level")}{more}",
                LevelStaircase(points, control.Levels));
    }

    /// <summary>The first fan, in order, that is left to the curve and runs it with <paramref name="kind"/>.</summary>
    private FanViewModel? FirstFollowing(ControlKindDto kind)
    {
        foreach (var fan in Fans)
        {
            if (!fan.IsAuto && fan.Control?.Kind == kind) return fan;
        }

        return null;
    }

    /// <summary>Fans that follow the curve other than as drawn. Boost fans count, though the chart draws no overlay for them.</summary>
    private int FollowingCount()
    {
        var count = 0;
        foreach (var fan in Fans)
        {
            if (!fan.IsAuto && fan.Control is { Kind: not ControlKindDto.Duty }) count++;
        }

        return count;
    }

    /// <summary>
    /// One mark per distinct limit, lowest first, when every fan the curve drives boosts over auto; otherwise null.
    /// Fans that share one limit get a plain "Limit" label; different limits name the fans each one caps.
    /// </summary>
    private BoostLimit[]? ComputeBoostLimits()
    {
        var fansByLimit = new SortedDictionary<double, List<string>>();
        foreach (var fan in Fans)
        {
            if (fan.IsAuto) continue;
            if (fan.Control is not { Kind: ControlKindDto.Boost } control) return null;

            if (!fansByLimit.TryGetValue(control.MaxPercent, out var names))
            {
                fansByLimit[control.MaxPercent] = names = [];
            }

            names.Add(fan.ShortName);
        }

        if (fansByLimit.Count == 0) return null;

        return fansByLimit.Count == 1
            ? fansByLimit.Select(limit => new BoostLimit(limit.Key, $"Limit +{limit.Key:0}%")).ToArray()
            : fansByLimit.Select(limit => new BoostLimit(limit.Key, $"{string.Join(", ", limit.Value)} +{limit.Key:0}%")).ToArray();
    }

    /// <summary>One point per firmware step: the step's temperature and the output the firmware table gives there.</summary>
    private static List<(double TemperatureC, double Percentage)> FirmwareTable(CurvePoint[] points, FanControlDto firmware)
    {
        var table = CurveMath.Resample(points, firmware);
        var steps = new List<(double TemperatureC, double Percentage)>(table.Length);
        for (var i = 0; i < table.Length; i++)
        {
            steps.Add((firmware.FirmwareTemperaturesC[i], table[i]));
        }

        return steps;
    }

    /// <summary>
    /// The staircase a level fan follows across the chart, as a line. The curve is linear between its points, so each
    /// switch is found where the curve crosses it rather than sampled.
    /// </summary>
    private static List<(double TemperatureC, double Percentage)> LevelStaircase(CurvePoint[] points, IReadOnlyList<FanLevelDto> levels)
    {
        // The curve bends only at its points, and a level can only change where the curve crosses a switch.
        var cuts = new SortedSet<double> { CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC };
        foreach (var point in points) cuts.Add(point.TemperatureC);

        var breaks = cuts.ToArray();
        for (var i = 1; i < breaks.Length; i++)
        {
            var from = breaks[i - 1];
            var to = breaks[i];
            var fromPercentage = CurveMath.Evaluate(points, from);
            var toPercentage = CurveMath.Evaluate(points, to);
            for (var level = 0; level < levels.Count - 1; level++)
            {
                // The switch point CurveMath.LevelFor uses.
                var switchAt = (levels[level].Percent + levels[level + 1].Percent) / 2;
                if ((fromPercentage - switchAt) * (toPercentage - switchAt) < 0)
                {
                    cuts.Add(from + ((switchAt - fromPercentage) / (toPercentage - fromPercentage) * (to - from)));
                }
            }
        }

        // Each step runs between two cuts, at the level the curve gives in its middle.
        var edges = cuts.ToArray();
        var staircase = new List<(double TemperatureC, double Percentage)>(edges.Length * 2);
        for (var i = 0; i + 1 < edges.Length; i++)
        {
            var percentage = levels[CurveMath.LevelFor(levels, CurveMath.Evaluate(points, (edges[i] + edges[i + 1]) / 2))].Percent;
            staircase.Add((edges[i], percentage));
            staircase.Add((edges[i + 1], percentage));
        }

        return staircase;
    }

    /// <summary>Compares by content: the points are lists, which records would compare by reference.</summary>
    private static bool SameOverlay(CurveOverlay? a, CurveOverlay? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.Kind == b.Kind && a.Caption == b.Caption && a.Points.SequenceEqual(b.Points);
}

/// <summary>
/// How the fans a curve drives follow it, where that differs from the curve as drawn. Points are in chart units: °C and
/// percent.
/// </summary>
public sealed record CurveOverlay(CurveOverlayKind Kind, string Caption, IReadOnlyList<(double TemperatureC, double Percentage)> Points);

/// <summary>The most a boost fan adds over auto, as the chart marks it.</summary>
public sealed record BoostLimit(double Percent, string Label);

public enum CurveOverlayKind
{
    /// <summary>The table the firmware is given: one output per temperature step it reads.</summary>
    FirmwareTable,

    /// <summary>A staircase of discrete speeds.</summary>
    Levels,
}
