using System;
using System.Collections.Generic;
using System.Linq;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace FanControl.WinUI3.Controls;

public sealed partial class FanCurveEditor : UserControl
{
    private const double ControlPointDiameter = 16d;
    private const double PreviewStepTemperature = 2d;
    private const double MinimumTemperatureGap = 0.1d;

    private bool _isUpdatingFromPreview;
    private string? _preferredFanId;
    private string? _preferredSensorId;
    private FanCurvePointEditorRow? _draggedRow;
    private uint _dragPointerId;

    private readonly FanControlService _service = FanControlService.Instance;
    private IReadOnlyList<HardwareItem> _fans = [];
    private IReadOnlyList<HardwareItem> _sensors = [];
    private bool _subscribed;

    public FanCurveEditor()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Loaded += (_, _) => SubscribeToService();
        Unloaded += (_, _) => UnsubscribeFromService();
    }

    public void ApplyLaunchOptions(FanCurveEditorLaunchOptions? options)
    {
        _preferredFanId = options?.PreselectedFanId;
        _preferredSensorId = options?.PreselectedSensorId;

        if (!IsLoaded)
        {
            return;
        }

        ApplyInitialSelections();
        UpdatePreview();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        ApplyInitialSelections();

        AddPointRow(30, 20);
        AddPointRow(45, 40);
        AddPointRow(60, 65);
        AddPointRow(75, 100);
        UpdatePreview();
    }

    private void ApplyInitialSelections()
    {
        ReloadDevices(force: true);
        SelectDevice(FanComboBox, _fans, _preferredFanId);
        SelectDevice(SensorComboBox, _sensors, _preferredSensorId);
    }

    private void SubscribeToService()
    {
        if (_subscribed) return;
        _service.Changed += OnServiceChanged;
        _subscribed = true;
    }

    private void UnsubscribeFromService()
    {
        if (!_subscribed) return;
        _service.Changed -= OnServiceChanged;
        _subscribed = false;
    }

    private void OnServiceChanged() => DispatcherQueue.TryEnqueue(() => ReloadDevices(force: false));

    /// <summary>Refreshes the fan and sensor pickers when the reported hardware changes, keeping the selection.</summary>
    private void ReloadDevices(bool force)
    {
        var state = _service.State;
        var fans = HardwareFormat.Fans(state);
        var sensors = HardwareFormat.Sensors(state);
        if (!force && SameDevices(_fans, fans) && SameDevices(_sensors, sensors))
        {
            return;
        }

        var selectedFanId = (FanComboBox.SelectedItem as HardwareItem)?.Id ?? _preferredFanId;
        var selectedSensorId = (SensorComboBox.SelectedItem as HardwareItem)?.Id ?? _preferredSensorId;

        _fans = fans;
        _sensors = sensors;
        FanComboBox.ItemsSource = fans;
        SensorComboBox.ItemsSource = sensors;
        SelectDevice(FanComboBox, fans, selectedFanId);
        SelectDevice(SensorComboBox, sensors, selectedSensorId);
    }

    private static bool SameDevices(IReadOnlyList<HardwareItem> current, IReadOnlyList<HardwareItem> next) =>
        current.Count == next.Count &&
        current.Zip(next).All(pair => pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name);

    private static void SelectDevice(ComboBox comboBox, IReadOnlyList<HardwareItem> devices, string? preferredDeviceId)
    {
        if (!string.IsNullOrWhiteSpace(preferredDeviceId))
        {
            for (var i = 0; i < devices.Count; i++)
            {
                if (string.Equals(devices[i].Id, preferredDeviceId, StringComparison.Ordinal))
                {
                    comboBox.SelectedIndex = i;
                    return;
                }
            }
        }

        if (devices.Count > 0 && comboBox.SelectedIndex < 0)
        {
            comboBox.SelectedIndex = 0;
        }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSummary();
    }

    private void AddPointClicked(object sender, RoutedEventArgs e)
    {
        var nextTemperature = 35d;
        var nextPercentage = 50d;
        var lastRow = PointsPanel.Children.OfType<FanCurvePointEditorRow>().LastOrDefault();
        if (lastRow is not null)
        {
            nextTemperature = Math.Min(lastRow.Temperature + 10d, 100d);
            nextPercentage = Math.Min(lastRow.Percentage + 10d, 100d);
        }

        AddPointRow(nextTemperature, nextPercentage);
        UpdatePreview();
    }

    private void PlotSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePreview();
    }

    private void AddPointRow(double temperature, double percentage)
    {
        var row = new FanCurvePointEditorRow
        {
            Temperature = temperature,
            Percentage = percentage
        };

        row.PointChanged += OnPointChanged;
        row.RemoveRequested += OnRemoveRequested;
        PointsPanel.Children.Add(row);
    }

    private void OnPointChanged(object? sender, EventArgs e)
    {
        if (_isUpdatingFromPreview)
        {
            return;
        }

        UpdatePreview();
    }

    private void OnRemoveRequested(object? sender, EventArgs e)
    {
        if (sender is not FanCurvePointEditorRow row)
        {
            return;
        }

        row.PointChanged -= OnPointChanged;
        row.RemoveRequested -= OnRemoveRequested;
        PointsPanel.Children.Remove(row);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        UpdateSummary();

        var controlPoints = GetOrderedControlPoints();
        var previewPoints = BuildPreviewPoints(controlPoints);
        var plotWidth = PlotCanvas.ActualWidth;
        var plotHeight = PlotCanvas.ActualHeight;

        PlotCanvas.Children.Clear();

        if (plotWidth <= ControlPointDiameter || plotHeight <= ControlPointDiameter || previewPoints.Length == 0)
        {
            return;
        }

        DrawGridLines(plotWidth, plotHeight);
        DrawCurveLine(previewPoints, plotWidth, plotHeight);
        DrawControlPoints(controlPoints, plotWidth, plotHeight);
    }

    private void DrawGridLines(double plotWidth, double plotHeight)
    {
        var gridBrush = GetThemeBrush("CardStrokeColorDefaultBrush", Colors.Gray);

        for (var percentage = 0d; percentage <= 100d; percentage += 25d)
        {
            var y = MapPercentageToY(percentage, plotHeight);
            PlotCanvas.Children.Add(new Line
            {
                X1 = ControlPointDiameter / 2d,
                Y1 = y,
                X2 = Math.Max(plotWidth - (ControlPointDiameter / 2d), ControlPointDiameter / 2d),
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1,
                Opacity = percentage is 0d or 100d ? 0.28 : 0.16
            });
        }

        for (var temperature = 0d; temperature <= 100d; temperature += 25d)
        {
            var x = MapTemperatureToX(temperature, plotWidth);
            PlotCanvas.Children.Add(new Line
            {
                X1 = x,
                Y1 = ControlPointDiameter / 2d,
                X2 = x,
                Y2 = Math.Max(plotHeight - (ControlPointDiameter / 2d), ControlPointDiameter / 2d),
                Stroke = gridBrush,
                StrokeThickness = 1,
                Opacity = temperature is 0d or 100d ? 0.28 : 0.12
            });
        }
    }

    private void DrawCurveLine(IReadOnlyList<CurveControlPoint> previewPoints, double plotWidth, double plotHeight)
    {
        var curveLine = new Polyline
        {
            Stroke = GetThemeBrush("AccentFillColorDefaultBrush", Colors.DodgerBlue),
            StrokeThickness = 3,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };

        foreach (var point in previewPoints)
        {
            curveLine.Points.Add(MapToCanvas(point, plotWidth, plotHeight));
        }

        PlotCanvas.Children.Add(curveLine);
    }

    private void DrawControlPoints(IReadOnlyList<CurveControlPoint> controlPoints, double plotWidth, double plotHeight)
    {
        var accentBrush = GetThemeBrush("AccentFillColorDefaultBrush", Colors.DodgerBlue);
        var outlineBrush = GetThemeBrush("SolidBackgroundFillColorBaseBrush", Colors.White);

        foreach (var point in controlPoints)
        {
            var canvasPoint = MapToCanvas(point, plotWidth, plotHeight);
            var handle = new Ellipse
            {
                Width = ControlPointDiameter,
                Height = ControlPointDiameter,
                Fill = accentBrush,
                Stroke = outlineBrush,
                StrokeThickness = 2,
                Tag = point.Row
            };

            handle.PointerPressed += PointHandlePointerPressed;
            Canvas.SetLeft(handle, canvasPoint.X - (ControlPointDiameter / 2d));
            Canvas.SetTop(handle, canvasPoint.Y - (ControlPointDiameter / 2d));
            PlotCanvas.Children.Add(handle);
        }
    }

    private CurveControlPoint[] GetOrderedControlPoints()
    {
        return PointsPanel.Children
            .OfType<FanCurvePointEditorRow>()
            .Select(row => new CurveControlPoint(
                row,
                Math.Clamp(row.Temperature, 0d, 100d),
                Math.Clamp(row.Percentage, 0d, 100d)))
            .OrderBy(point => point.Temperature)
            .ToArray();
    }

    private static CurveControlPoint[] BuildPreviewPoints(IReadOnlyList<CurveControlPoint> controlPoints)
    {
        if (controlPoints.Count == 0)
        {
            return [];
        }

        var previewPoints = new List<CurveControlPoint>();
        for (var temperature = 0d; temperature <= 100d; temperature += PreviewStepTemperature)
        {
            previewPoints.Add(new CurveControlPoint(null, temperature, SamplePercentage(controlPoints, temperature)));
        }

        if (previewPoints[^1].Temperature < 100d)
        {
            previewPoints.Add(new CurveControlPoint(null, 100d, SamplePercentage(controlPoints, 100d)));
        }

        return [.. previewPoints];
    }

    private static double SamplePercentage(IReadOnlyList<CurveControlPoint> controlPoints, double temperature)
    {
        if (controlPoints.Count == 1)
        {
            return controlPoints[0].Percentage;
        }

        if (temperature <= controlPoints[0].Temperature)
        {
            return Interpolate(controlPoints[0], controlPoints[1], temperature);
        }

        var lastIndex = controlPoints.Count - 1;
        if (temperature >= controlPoints[lastIndex].Temperature)
        {
            return Interpolate(controlPoints[lastIndex - 1], controlPoints[lastIndex], temperature);
        }

        for (var index = 0; index < lastIndex; index++)
        {
            var start = controlPoints[index];
            var end = controlPoints[index + 1];
            if (temperature >= start.Temperature && temperature <= end.Temperature)
            {
                return Interpolate(start, end, temperature);
            }
        }

        return controlPoints[lastIndex].Percentage;
    }

    private static double Interpolate(CurveControlPoint start, CurveControlPoint end, double temperature)
    {
        var deltaTemperature = end.Temperature - start.Temperature;
        if (Math.Abs(deltaTemperature) < double.Epsilon)
        {
            return Math.Clamp(end.Percentage, 0d, 100d);
        }

        var ratio = (temperature - start.Temperature) / deltaTemperature;
        var percentage = start.Percentage + ((end.Percentage - start.Percentage) * ratio);
        return Math.Clamp(percentage, 0d, 100d);
    }

    private static Point MapToCanvas(CurveControlPoint point, double plotWidth, double plotHeight)
    {
        return new Point(
            MapTemperatureToX(point.Temperature, plotWidth),
            MapPercentageToY(point.Percentage, plotHeight));
    }

    private static double MapTemperatureToX(double temperature, double plotWidth)
    {
        var drawableWidth = Math.Max(plotWidth - ControlPointDiameter, 0d);
        return (ControlPointDiameter / 2d) + (Math.Clamp(temperature, 0d, 100d) / 100d * drawableWidth);
    }

    private static double MapPercentageToY(double percentage, double plotHeight)
    {
        var drawableHeight = Math.Max(plotHeight - ControlPointDiameter, 0d);
        return (ControlPointDiameter / 2d) + ((100d - Math.Clamp(percentage, 0d, 100d)) / 100d * drawableHeight);
    }

    private static Brush GetThemeBrush(string resourceKey, Windows.UI.Color fallbackColor)
    {
        return Application.Current.Resources.TryGetValue(resourceKey, out var resource) && resource is Brush brush
            ? brush
            : new SolidColorBrush(fallbackColor);
    }

    private void PointHandlePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: FanCurvePointEditorRow row })
        {
            return;
        }

        var pointerPoint = e.GetCurrentPoint(PlotCanvas);
        if (!pointerPoint.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _draggedRow = row;
        _dragPointerId = e.Pointer.PointerId;
        PlotCanvas.CapturePointer(e.Pointer);
        UpdateDraggedPoint(pointerPoint.Position);
        e.Handled = true;
    }

    private void PlotCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_draggedRow is null || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }

        UpdateDraggedPoint(e.GetCurrentPoint(PlotCanvas).Position);
        e.Handled = true;
    }

    private void PlotCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_draggedRow is null || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }

        ClearDraggedPoint();
        e.Handled = true;
    }

    private void PlotCanvasPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_draggedRow is null)
        {
            return;
        }

        ClearDraggedPoint();
    }

    private void UpdateDraggedPoint(Point position)
    {
        if (_draggedRow is null)
        {
            return;
        }

        var plotWidth = PlotCanvas.ActualWidth;
        var plotHeight = PlotCanvas.ActualHeight;
        if (plotWidth <= ControlPointDiameter || plotHeight <= ControlPointDiameter)
        {
            return;
        }

        var controlPoints = GetOrderedControlPoints();
        var draggedIndex = Array.FindIndex(controlPoints, point => ReferenceEquals(point.Row, _draggedRow));
        if (draggedIndex < 0)
        {
            return;
        }

        var drawableWidth = Math.Max(plotWidth - ControlPointDiameter, 1d);
        var drawableHeight = Math.Max(plotHeight - ControlPointDiameter, 1d);
        var proposedTemperature = ((position.X - (ControlPointDiameter / 2d)) / drawableWidth) * 100d;
        var proposedPercentage = 100d - (((position.Y - (ControlPointDiameter / 2d)) / drawableHeight) * 100d);

        var minTemperature = draggedIndex == 0
            ? 0d
            : Math.Min(100d, controlPoints[draggedIndex - 1].Temperature + MinimumTemperatureGap);
        var maxTemperature = draggedIndex == controlPoints.Length - 1
            ? 100d
            : Math.Max(0d, controlPoints[draggedIndex + 1].Temperature - MinimumTemperatureGap);
        if (minTemperature > maxTemperature)
        {
            minTemperature = maxTemperature = controlPoints[draggedIndex].Temperature;
        }

        _isUpdatingFromPreview = true;
        _draggedRow.Temperature = Math.Round(Math.Clamp(proposedTemperature, minTemperature, maxTemperature), 1);
        _draggedRow.Percentage = Math.Round(Math.Clamp(proposedPercentage, 0d, 100d), 1);
        _isUpdatingFromPreview = false;

        UpdatePreview();
    }

    private void ClearDraggedPoint()
    {
        _draggedRow = null;
        _dragPointerId = 0;
        PlotCanvas.ReleasePointerCaptures();
    }

    private void UpdateSummary()
    {
        var selectedFan = FanComboBox.SelectedItem as HardwareItem;
        var selectedSensor = SensorComboBox.SelectedItem as HardwareItem;
        var pointCount = PointsPanel.Children.OfType<FanCurvePointEditorRow>().Count();

        SelectionSummaryText.Text = selectedFan is null || selectedSensor is null
            ? "Select the fan, pair it with a sensor, and adjust the points for the response curve."
            : $"{selectedFan.Name} will react to {selectedSensor.Name} using {pointCount} curve points.";
    }

    private sealed record CurveControlPoint(FanCurvePointEditorRow? Row, double Temperature, double Percentage);
}
