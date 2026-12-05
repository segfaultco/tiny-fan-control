using System;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// Interactive plot of a fan's drafted curve: drag points to move them, double-click empty space to add one.
/// Also marks where the fan runs at the sensor's current temperature.
/// </summary>
public sealed partial class CurveChart : UserControl
{
    public static readonly DependencyProperty FanProperty = DependencyProperty.Register(
        nameof(Fan),
        typeof(FanViewModel),
        typeof(CurveChart),
        new PropertyMetadata(null, (d, e) => ((CurveChart)d).OnFanChanged((FanViewModel?)e.OldValue)));

    private const double HandleSize = 14;
    private const double SelectedHandleSize = 18;
    private const double AxisWidth = 40;
    private const double AxisHeight = 22;
    private const double EdgePadding = 10;

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private CurvePointViewModel? _dragged;
    private uint _dragPointerId;

    public CurveChart()
    {
        Content = _canvas;
        _canvas.SizeChanged += (_, _) => Redraw();
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.PointerCanceled += OnPointerReleased;
        _canvas.PointerCaptureLost += (_, _) => _dragged = null;
        _canvas.DoubleTapped += OnDoubleTapped;
        ActualThemeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Subscribe(Fan);
        Unloaded += (_, _) => Unsubscribe(Fan);
    }

    public FanViewModel? Fan
    {
        get => (FanViewModel?)GetValue(FanProperty);
        set => SetValue(FanProperty, value);
    }

    private double PlotLeft => AxisWidth;

    private double PlotTop => EdgePadding;

    private double PlotWidth => Math.Max(_canvas.ActualWidth - AxisWidth - EdgePadding, 0);

    private double PlotHeight => Math.Max(_canvas.ActualHeight - AxisHeight - EdgePadding, 0);

    private void OnFanChanged(FanViewModel? oldFan)
    {
        _dragged = null;
        Unsubscribe(oldFan);
        if (IsLoaded) Subscribe(Fan);
        Redraw();
    }

    private void Subscribe(FanViewModel? fan)
    {
        if (fan is null) return;
        fan.CurveChanged -= OnCurveChanged;
        fan.CurveChanged += OnCurveChanged;
        Redraw();
    }

    private void Unsubscribe(FanViewModel? fan)
    {
        if (fan is not null) fan.CurveChanged -= OnCurveChanged;
    }

    private void OnCurveChanged(object? sender, EventArgs e) => Redraw();

    private double X(double temperatureC) => PlotLeft + (temperatureC / CurveMath.MaxTemperatureC * PlotWidth);

    private double Y(double percentage) => PlotTop + ((100 - percentage) / 100 * PlotHeight);

    private double TemperatureAt(double x) => (x - PlotLeft) / PlotWidth * CurveMath.MaxTemperatureC;

    private double PercentageAt(double y) => 100 - ((y - PlotTop) / PlotHeight * 100);

    private void Redraw()
    {
        _canvas.Children.Clear();
        if (Fan is not { } fan || PlotWidth <= HandleSize || PlotHeight <= HandleSize) return;

        DrawAxes();

        var points = fan.Points;
        if (points.Count == 0) return;

        var accent = ThemeBrush("AccentFillColorDefaultBrush");

        // Flat before the first and after the last point, matching how the service evaluates the curve.
        var line = new Polyline
        {
            Stroke = accent,
            StrokeThickness = 2.5,
            StrokeLineJoin = PenLineJoin.Round,
        };
        var area = new Polygon { Fill = accent, Opacity = 0.12 };

        line.Points.Add(new Point(X(CurveMath.MinTemperatureC), Y(points[0].Percentage)));
        foreach (var point in points)
        {
            line.Points.Add(new Point(X(point.TemperatureC), Y(point.Percentage)));
        }

        line.Points.Add(new Point(X(CurveMath.MaxTemperatureC), Y(points[^1].Percentage)));

        foreach (var point in line.Points)
        {
            area.Points.Add(point);
        }

        area.Points.Add(new Point(X(CurveMath.MaxTemperatureC), Y(0)));
        area.Points.Add(new Point(X(CurveMath.MinTemperatureC), Y(0)));

        _canvas.Children.Add(area);
        _canvas.Children.Add(line);

        if (fan.OperatingPoint is { } operating)
        {
            DrawOperatingPoint(operating.TemperatureC, operating.Percentage);
        }

        DrawHandles(fan, accent);
    }

    private void DrawAxes()
    {
        var gridBrush = ThemeBrush("ControlStrokeColorDefaultBrush");
        var labelBrush = ThemeBrush("TextFillColorSecondaryBrush");

        for (var percentage = 0; percentage <= 100; percentage += 25)
        {
            var y = Y(percentage);
            _canvas.Children.Add(new Line
            {
                X1 = PlotLeft, Y1 = y, X2 = PlotLeft + PlotWidth, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 1,
            });
            AddLabel($"{percentage}%", 0, y - 8, AxisWidth - 8, TextAlignment.Right, labelBrush);
        }

        for (var temperature = 0; temperature <= 100; temperature += 20)
        {
            var x = X(temperature);
            _canvas.Children.Add(new Line
            {
                X1 = x, Y1 = PlotTop, X2 = x, Y2 = PlotTop + PlotHeight,
                Stroke = gridBrush, StrokeThickness = 1,
            });
            AddLabel($"{temperature} °C", x - 24, PlotTop + PlotHeight + 4, 48, TextAlignment.Center, labelBrush);
        }
    }

    private void DrawOperatingPoint(double temperatureC, double percentage)
    {
        var brush = ThemeBrush("SystemFillColorCautionBrush");
        var x = X(Math.Clamp(temperatureC, CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC));
        var y = Y(percentage);

        // A DoubleCollection can't be shared between shapes, so each line gets its own.
        _canvas.Children.Add(new Line { X1 = x, Y1 = y, X2 = x, Y2 = PlotTop + PlotHeight, Stroke = brush, StrokeDashArray = [3, 3] });
        _canvas.Children.Add(new Line { X1 = PlotLeft, Y1 = y, X2 = x, Y2 = y, Stroke = brush, StrokeDashArray = [3, 3] });

        var dot = new Ellipse { Width = 10, Height = 10, Fill = brush, IsHitTestVisible = false };
        Canvas.SetLeft(dot, x - 5);
        Canvas.SetTop(dot, y - 5);
        _canvas.Children.Add(dot);

        // Keep the label inside the plot: right of the marker, or left of it near the right edge.
        const double labelWidth = 120;
        var onLeft = x + 8 + labelWidth > PlotLeft + PlotWidth;
        AddLabel(
            $"Now {temperatureC:0} °C → {percentage:0}%",
            onLeft ? x - 8 - labelWidth : x + 8,
            Math.Min(y + 6, PlotTop + PlotHeight - 18),
            labelWidth,
            onLeft ? TextAlignment.Right : TextAlignment.Left,
            brush);
    }

    private void DrawHandles(FanViewModel fan, Brush accent)
    {
        var surface = ThemeBrush("SolidBackgroundFillColorBaseBrush");

        foreach (var point in fan.Points)
        {
            var selected = ReferenceEquals(point, fan.SelectedPoint);
            var size = selected ? SelectedHandleSize : HandleSize;
            var handle = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = selected ? surface : accent,
                Stroke = selected ? accent : surface,
                StrokeThickness = selected ? 4 : 2,
                Tag = point,
                // Lets a touch drag move the point instead of scrolling the page.
                ManipulationMode = ManipulationModes.All,
            };

            ToolTipService.SetToolTip(handle, point.Label);
            handle.PointerPressed += OnHandlePressed;
            Canvas.SetLeft(handle, X(point.TemperatureC) - (size / 2));
            Canvas.SetTop(handle, Y(point.Percentage) - (size / 2));
            _canvas.Children.Add(handle);
        }
    }

    private void AddLabel(string text, double left, double top, double width, TextAlignment alignment, Brush brush)
    {
        var label = new TextBlock
        {
            Text = text,
            Width = width,
            TextAlignment = alignment,
            Foreground = brush,
            FontSize = 11,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        _canvas.Children.Add(label);
    }

    private void OnHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CurvePointViewModel point } || Fan is not { } fan) return;

        var pointer = e.GetCurrentPoint(_canvas);
        if (pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !pointer.Properties.IsLeftButtonPressed) return;

        _dragged = point;
        _dragPointerId = e.Pointer.PointerId;
        _canvas.CapturePointer(e.Pointer);
        fan.SelectedPoint = point;
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragged is null || Fan is not { } fan || e.Pointer.PointerId != _dragPointerId) return;

        var position = e.GetCurrentPoint(_canvas).Position;
        fan.MovePoint(_dragged, TemperatureAt(position.X), PercentageAt(position.Y));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragged is null || e.Pointer.PointerId != _dragPointerId) return;

        _dragged = null;
        _canvas.ReleasePointerCaptures();
        e.Handled = true;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Fan is not { } fan || e.OriginalSource is Ellipse) return;

        var position = e.GetPosition(_canvas);
        if (position.X < PlotLeft || position.X > PlotLeft + PlotWidth || position.Y < PlotTop || position.Y > PlotTop + PlotHeight)
        {
            return;
        }

        fan.AddPointAt(TemperatureAt(position.X), PercentageAt(position.Y));
        e.Handled = true;
    }

    private static Brush ThemeBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Colors.Gray);
}
