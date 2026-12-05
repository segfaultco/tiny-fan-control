using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// One fan: live readings from the service plus a local draft of its curve settings. The draft reaches the
/// service only through <see cref="ApplyCommand"/>. While the draft matches what the service runs, it follows
/// changes made elsewhere (for example from the CLI); once edited, it is kept until applied or reverted.
/// </summary>
public sealed partial class FanViewModel : ObservableObject
{
    private const double DraftTolerance = 0.001;

    private readonly MainViewModel _owner;
    private FanInfo _info;
    private bool _batching;
    private bool _draftChangedInBatch;

    // Last values the commands and the chart were told about; refreshes only notify when these change.
    private bool _canApply;
    private bool _canRemovePoint;
    private float? _chartTemperatureC;

    public FanViewModel(MainViewModel owner, FanInfo info)
    {
        _owner = owner;
        _info = info;
        Id = info.Id;
        Name = info.Name;
        Points.CollectionChanged += (_, _) => OnDraftChanged();
        ResetDraft();
        RefreshLive();
    }

    /// <summary>Raised when anything the curve chart draws changes.</summary>
    public event EventHandler? CurveChanged;

    public string Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    public ObservableCollection<SensorViewModel> Sensors => _owner.Sensors;

    // Live readings. Stored rather than computed so that a refresh notifies only the values that changed:
    // every notification costs a binding update in each list and view that shows the fan.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadOnly))]
    public partial bool IsControllable { get; private set; }

    public bool IsReadOnly => !IsControllable;

    [ObservableProperty]
    public partial string RpmText { get; private set; } = "";

    [ObservableProperty]
    public partial string TargetText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasTarget { get; private set; }

    [ObservableProperty]
    public partial double TargetValue { get; private set; }

    /// <summary>Second line in fan lists: what the service is doing with this fan right now.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    public string SensorName => SelectedSensor?.Name ?? "No sensor";

    [ObservableProperty]
    public partial string SensorTemperatureText { get; private set; } = "";

    /// <summary>Where the drafted curve puts the fan at the selected sensor's current temperature.</summary>
    public (double TemperatureC, double Percentage)? OperatingPoint =>
        CurveEnabled && SelectedSensor?.TemperatureC is { } temperature && Points.Count > 0
            ? (temperature, CurveMath.Evaluate(DraftPoints(), temperature))
            : null;

    // Draft.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurveDisabled))]
    public partial bool CurveEnabled { get; set; }

    public bool IsCurveDisabled => !CurveEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SensorName))]
    public partial SensorViewModel? SelectedSensor { get; set; }

    public ObservableCollection<CurvePointViewModel> Points { get; } = [];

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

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
            CurveEnabled = true;
            ReplacePoints(preset.Points);
            SelectedPoint = null;
        }
        finally
        {
            _batching = false;
        }

        OnDraftChanged();
    }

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
        _info.IsControllable &&
        _owner.IsConnected &&
        (!CurveEnabled || (SelectedSensor is not null && Points.Count > 0));

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        ErrorMessage = null;
        try
        {
            if (CurveEnabled)
            {
                var curve = new FanCurve(SelectedSensor!.Id, DraftPoints(), (float)HysteresisC, (int)ProbeIntervalMs);
                await _owner.Service.ApplyCurveAsync(Id, curve);
            }
            else
            {
                await _owner.Service.DetachCurveAsync(Id);
            }

            // Take the service's answer now rather than when its Changed event is dispatched, then adopt it.
            _owner.Sync();
            ResetDraft();
        }
        catch (Exception ex)
        {
            ErrorMessage = FanControlService.Describe(ex);
        }
    }

    [RelayCommand]
    private void Revert()
    {
        ErrorMessage = null;
        ResetDraft();
    }

    internal void Update(FanInfo info)
    {
        var wasDirty = IsDirty;
        _info = info;
        Name = info.Name;

        if (wasDirty)
        {
            // The kept draft is unchanged; only whether it still differs from the applied curve can change.
            RefreshDraftState();
        }
        else
        {
            ResetDraft();
        }

        RefreshLive();
    }

    /// <summary>Blanks the readings once the service stops answering.</summary>
    internal void MarkStale()
    {
        _info = _info with { Rpm = null, TargetPercentage = null };
    }

    /// <summary>
    /// Re-reads values that change on every refresh, including sensor temperatures and connection state. Only the
    /// values that differ from what is shown raise notifications.
    /// </summary>
    internal void RefreshLive()
    {
        var info = _info;
        IsControllable = info.IsControllable;
        RpmText = Format.Rpm(info.Rpm);
        TargetText = info.Curve is null ? "—" : Format.Percent(info.TargetPercentage);
        HasTarget = info.Curve is not null && info.TargetPercentage is not null;
        TargetValue = HasTarget ? info.TargetPercentage!.Value : 0;
        StatusText = FormatStatus(info);
        SensorTemperatureText = Format.Temperature(SelectedSensor?.TemperatureC);
        UpdateCommandStates();

        // The chart's "now" marker follows the selected sensor; nothing else it draws changes on a refresh.
        var temperature = SelectedSensor?.TemperatureC;
        if (temperature != _chartTemperatureC)
        {
            _chartTemperatureC = temperature;
            CurveChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private string FormatStatus(FanInfo info)
    {
        if (!info.IsControllable) return "Monitor only";
        if (info.Curve is not { } curve) return "Not managed";
        return _owner.FindSensor(curve.SensorId) is { } sensor
            ? $"{sensor.Name} · {sensor.TemperatureText}"
            : "Sensor unavailable";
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

    partial void OnCurveEnabledChanged(bool value) => OnDraftChanged();

    partial void OnSelectedSensorChanged(SensorViewModel? value)
    {
        SensorTemperatureText = Format.Temperature(value?.TemperatureC);
        _chartTemperatureC = value?.TemperatureC;
        OnDraftChanged();
    }

    partial void OnHysteresisCChanged(double value)
    {
        // An emptied NumberBox reports NaN.
        if (double.IsNaN(value))
        {
            HysteresisC = _info.Curve?.HysteresisC ?? FanCurve.DefaultHysteresisC;
            return;
        }

        OnDraftChanged();
    }

    partial void OnProbeIntervalMsChanged(double value)
    {
        if (double.IsNaN(value))
        {
            ProbeIntervalMs = _info.Curve?.ProbeIntervalMs ?? FanCurve.DefaultProbeIntervalMs;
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

    private void ResetDraft()
    {
        _batching = true;
        _draftChangedInBatch = false;
        try
        {
            var curve = _info.Curve;
            CurveEnabled = curve is not null;
            SelectedSensor = curve is null ? Sensors.FirstOrDefault() : _owner.FindSensor(curve.SensorId);
            HysteresisC = curve?.HysteresisC ?? FanCurve.DefaultHysteresisC;
            ProbeIntervalMs = curve?.ProbeIntervalMs ?? FanCurve.DefaultProbeIntervalMs;

            // Rebuilding identical points would reset the point list and any box being typed in on every refresh.
            var points = curve?.Points ?? CurvePresets.Default.Points;
            if (!SamePoints(points)) ReplacePoints(points);
        }
        finally
        {
            _batching = false;
        }

        // Every refresh of an unedited fan resets its draft; usually to what it already was.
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
        if (!CurveEnabled) return applied is not null;
        if (applied is null) return true;

        return SelectedSensor?.Id != applied.SensorId ||
               Math.Abs(HysteresisC - applied.HysteresisC) > DraftTolerance ||
               Math.Abs(ProbeIntervalMs - applied.ProbeIntervalMs) > DraftTolerance ||
               !SamePoints(applied.Points);
    }

    // Runs twice per fan on every refresh, so no LINQ.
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
}
