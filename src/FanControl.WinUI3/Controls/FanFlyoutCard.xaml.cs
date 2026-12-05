using System;
using System.Collections.Generic;
using System.Linq;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

/// <summary>Expandable per-fan card in the tray flyout with a compact curve editor.</summary>
public sealed partial class FanFlyoutCard : UserControl
{
    private readonly FanControlService _service = FanControlService.Instance;
    private IReadOnlyList<SensorInfo> _sensors = [];
    private bool _isUpdating;

    public FanFlyoutCard()
    {
        InitializeComponent();
    }

    /// <summary>Raised when the user expands this card, so the host can collapse the others.</summary>
    public event EventHandler? Expanding;

    public string FanId { get; private set; } = "";

    public bool IsExpanded
    {
        get => CardExpander.IsExpanded;
        set => CardExpander.IsExpanded = value;
    }

    public void Update(FanInfo fan, IReadOnlyList<SensorInfo> sensors)
    {
        _isUpdating = true;
        try
        {
            FanId = fan.Id;
            FanNameText.Text = fan.Name;
            SpeedText.Text = HardwareFormat.SpeedLabel(fan);
            AutomationProperties.SetName(CardExpander, fan.Name);

            // Temperatures change on every refresh; only rebuild the list when the sensors themselves change.
            if (!SameSensors(_sensors, sensors))
            {
                _sensors = sensors;
                SensorComboBox.ItemsSource = sensors;
            }

            SensorComboBox.SelectedIndex = IndexOfSensor(sensors, fan.Curve.SensorId);
            NotAttachedText.Visibility = fan.Attached ? Visibility.Collapsed : Visibility.Visible;
            DetachButton.Visibility = fan.Attached ? Visibility.Visible : Visibility.Collapsed;
            UpdatePoints(fan.Curve.Points);
        }
        finally
        {
            _isUpdating = false;
        }
    }

    private void UpdatePoints(IReadOnlyList<CurvePoint> points)
    {
        while (PointsPanel.Children.Count > points.Count)
        {
            var row = (FanFlyoutPointRow)PointsPanel.Children[^1];
            row.PointEdited -= OnPointEdited;
            row.RemoveRequested -= OnRemoveRequested;
            PointsPanel.Children.RemoveAt(PointsPanel.Children.Count - 1);
        }

        while (PointsPanel.Children.Count < points.Count)
        {
            var row = new FanFlyoutPointRow();
            row.PointEdited += OnPointEdited;
            row.RemoveRequested += OnRemoveRequested;
            PointsPanel.Children.Add(row);
        }

        for (var i = 0; i < points.Count; i++)
        {
            var (min, max) = TemperatureBounds(points, i);
            ((FanFlyoutPointRow)PointsPanel.Children[i]).Update(i, points[i], min, max);
        }
    }

    private void OnPointEdited(object? sender, EventArgs e)
    {
        if (_isUpdating || sender is not FanFlyoutPointRow row) return;
        _service.SetCurvePoint(FanId, row.Index, row.Temperature, row.Percentage);
    }

    private void OnRemoveRequested(object? sender, EventArgs e)
    {
        if (sender is FanFlyoutPointRow row) _service.RemoveCurvePoint(FanId, row.Index);
    }

    private void OnSensorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdating || SensorComboBox.SelectedItem is not SensorInfo sensor) return;
        _service.SetCurveSensor(FanId, sensor.Id);
    }

    private void OnAddPointClicked(object sender, RoutedEventArgs e) => _service.AddCurvePoint(FanId);

    private async void OnApplyClicked(object sender, RoutedEventArgs e) => await _service.ApplyCurveAsync(FanId);

    private async void OnDetachClicked(object sender, RoutedEventArgs e) => await _service.DetachCurveAsync(FanId);

    private void OnExpanding(Expander sender, ExpanderExpandingEventArgs args) => Expanding?.Invoke(this, EventArgs.Empty);

    private static bool SameSensors(IReadOnlyList<SensorInfo> current, IReadOnlyList<SensorInfo> next) =>
        current.Count == next.Count &&
        current.Zip(next).All(pair => pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name);

    private static int IndexOfSensor(IReadOnlyList<SensorInfo> sensors, string sensorId)
    {
        for (var i = 0; i < sensors.Count; i++)
        {
            if (string.Equals(sensors[i].Id, sensorId, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    private static (double Min, double Max) TemperatureBounds(IReadOnlyList<CurvePoint> points, int index)
    {
        var min = index > 0 ? points[index - 1].TemperatureC + 1 : 0;
        var max = index < points.Count - 1 ? points[index + 1].TemperatureC - 1 : 100;
        return (Math.Min(min, max), Math.Max(min, max));
    }
}
