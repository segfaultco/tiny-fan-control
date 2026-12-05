using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// Interactive plot of a fan's drafted curve, drawn as a dot matrix: each column of square cells is a slice of
/// temperature, lit up to the fan speed the curve gives there. Drag a handle to move a point, double-click empty
/// space to add one. The column at the sensor's current temperature is highlighted. Disabling the control fades it
/// and ignores input.
/// </summary>
/// <remarks>
/// The matrix can hold thousands of cells, so it is painted into one bitmap at the screen's pixel density
/// instead of being built from shapes. Cell pitch and gap are whole device pixels, which keeps cells crisp.
/// </remarks>
public sealed partial class CurveChart : UserControl
{
    public static readonly DependencyProperty FanProperty = DependencyProperty.Register(
        nameof(Fan),
        typeof(FanViewModel),
        typeof(CurveChart),
        new PropertyMetadata(null, (d, e) => ((CurveChart)d).OnFanChanged((FanViewModel?)e.OldValue)));

    private const double HandleSize = 12;
    private const double SelectedHandleSize = 16;
    private const double AxisWidth = 36;
    private const double AxisHeight = 18;
    private const double EdgePadding = 8;

    /// <summary>Distance from one cell to the next, and the empty space between them, in DIPs.</summary>
    private const double CellPitch = 10;
    private const double CellGap = 2.5;

    private const double DisabledOpacity = 0.35;

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Image _matrix = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private WriteableBitmap? _bitmap;
    private byte[] _pixels = [];
    private int _bitmapPitchPx;

    // Matrix layout in device pixels, recomputed on every redraw.
    private double _scale = 1;
    private int _pitchPx;
    private int _gapPx;
    private int _columns;
    private int _rows;

    /// <summary>Everything the last drawing showed; a redraw with the same inputs does nothing.</summary>
    private string? _drawnKey;
    private bool _redrawQueued;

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
        IsEnabledChanged += (_, _) => ApplyEnabledState();
        Loaded += (_, _) =>
        {
            ApplyEnabledState();
            if (XamlRoot is { } root) root.Changed += OnXamlRootChanged;
            Subscribe(Fan);
        };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is { } root) root.Changed -= OnXamlRootChanged;
            Unsubscribe(Fan);
        };
    }

    public FanViewModel? Fan
    {
        get => (FanViewModel?)GetValue(FanProperty);
        set => SetValue(FanProperty, value);
    }

    // Snapped to device pixels so the bitmap lands on whole pixels.
    private double PlotLeft => Math.Round(AxisWidth * _scale) / _scale;

    private double PlotTop => Math.Round(EdgePadding * _scale) / _scale;

    private double PlotWidth => _columns * _pitchPx / _scale;

    private double PlotHeight => _rows * _pitchPx / _scale;

    /// <summary>Still shows the curve while disabled, faded, so it's clear what would apply when enabled.</summary>
    private void ApplyEnabledState()
    {
        Opacity = IsEnabled ? 1 : DisabledOpacity;
        _canvas.IsHitTestVisible = IsEnabled;
    }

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

    /// <summary>
    /// A service refresh or a single drag step raises <see cref="FanViewModel.CurveChanged"/> several times; redraw
    /// once, after the burst.
    /// </summary>
    private void OnCurveChanged(object? sender, EventArgs e)
    {
        if (_redrawQueued) return;
        _redrawQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _redrawQueued = false;
            Redraw();
        });

        if (!_redrawQueued) Redraw();
    }

    // A DPI change moves the window to a different pixel grid.
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(sender.RasterizationScale - _scale) > 0.001) Redraw();
    }

    private double X(double temperatureC) => PlotLeft + (temperatureC / CurveMath.MaxTemperatureC * PlotWidth);

    private double Y(double percentage) => PlotTop + ((100 - percentage) / 100 * PlotHeight);

    private double TemperatureAt(double x) => (x - PlotLeft) / PlotWidth * CurveMath.MaxTemperatureC;

    private double PercentageAt(double y) => 100 - ((y - PlotTop) / PlotHeight * 100);

    /// <summary>Fits as many whole cells as the space allows, snapped to device pixels.</summary>
    private void UpdateLayoutMetrics()
    {
        _scale = XamlRoot?.RasterizationScale ?? 1;
        _pitchPx = Math.Max(4, (int)Math.Round(CellPitch * _scale));
        _gapPx = Math.Clamp((int)Math.Round(CellGap * _scale), 1, _pitchPx - 2);

        var widthPx = (_canvas.ActualWidth - AxisWidth - EdgePadding) * _scale;
        var heightPx = (_canvas.ActualHeight - AxisHeight - EdgePadding) * _scale;

        // The last cell needs no trailing gap.
        _columns = Math.Max(0, (int)((widthPx + _gapPx) / _pitchPx));
        _rows = Math.Max(0, (int)((heightPx + _gapPx) / _pitchPx));
    }

    private void Redraw()
    {
        UpdateLayoutMetrics();
        var fan = Fan is { } current && _columns >= 4 && _rows >= 4 ? current : null;
        var operating = fan?.OperatingPoint;
        var key = fan is null ? null : DrawKey(fan, operating);

        // Most refreshes change nothing shown: the reading moved within the same degree and column.
        if (key == _drawnKey) return;
        _drawnKey = key;
        _canvas.Children.Clear();
        if (fan is null) return;

        DrawMatrix(fan, operating);
        DrawAxisLabels();

        if (operating is { } now) DrawOperatingLabel(now.TemperatureC, now.Percentage);

        DrawHandles(fan);
    }

    /// <summary>Everything the drawing depends on, as one comparable value.</summary>
    private string DrawKey(FanViewModel fan, (double TemperatureC, double Percentage)? operating)
    {
        var selected = fan.SelectedPoint is { } point ? fan.Points.IndexOf(point) : -1;
        var key = new StringBuilder(96).Append(
            CultureInfo.InvariantCulture,
            $"{_scale}|{_columns}x{_rows}|{ActualTheme}|{fan.Id}|{selected}");

        foreach (var p in fan.Points)
        {
            key.Append(CultureInfo.InvariantCulture, $"|{p.TemperatureC},{p.Percentage}");
        }

        // The label shows whole numbers, so finer movement of the reading changes nothing on screen.
        if (operating is { } now)
        {
            key.Append(CultureInfo.InvariantCulture, $"|now {now.TemperatureC:0},{now.Percentage:0},{ColumnAt(now.TemperatureC)}");
        }

        return key.ToString();
    }

    private void DrawMatrix(FanViewModel fan, (double TemperatureC, double Percentage)? operating)
    {
        var widthPx = (_columns * _pitchPx) - _gapPx;
        var heightPx = (_rows * _pitchPx) - _gapPx;

        // Gaps and trimmed corners are never painted, so the buffer only needs to start clean, and a new one does.
        if (_bitmap is null || _bitmap.PixelWidth != widthPx || _bitmap.PixelHeight != heightPx || _bitmapPitchPx != _pitchPx)
        {
            _bitmap = new WriteableBitmap(widthPx, heightPx);
            _pixels = new byte[widthPx * heightPx * 4];
            _bitmapPitchPx = _pitchPx;
            _matrix.Source = _bitmap;
        }

        var accent = ThemeColor("AccentFillColorDefaultBrush");
        var caution = ThemeColor("SystemFillColorCautionBrush");
        var idle = ThemeColor("DividerStrokeColorDefaultBrush");
        (uint Cap, uint Body, uint Off) normal = (Premultiply(accent), Premultiply(WithAlpha(accent, 0.55)), Premultiply(idle));
        (uint Cap, uint Body, uint Off) highlighted = (Premultiply(caution), Premultiply(WithAlpha(caution, 0.55)), Premultiply(WithAlpha(idle, 2)));

        var pixels = MemoryMarshal.Cast<byte, uint>(_pixels.AsSpan());
        var points = fan.DraftPoints();
        var operatingColumn = operating is { } now ? ColumnAt(now.TemperatureC) : -1;

        for (var column = 0; column < _columns; column++)
        {
            // Each column shows the curve at the temperature in its middle.
            var temperature = (column + 0.5) / _columns * CurveMath.MaxTemperatureC;
            var percentage = points.Length > 0 ? CurveMath.Evaluate(points, temperature) : 0;
            var lit = (int)Math.Round(percentage / 100 * _rows);
            var colors = column == operatingColumn ? highlighted : normal;

            for (var row = 0; row < _rows; row++)
            {
                // Row 0 is the bottom of the chart.
                var color = row >= lit ? colors.Off : row == lit - 1 ? colors.Cap : colors.Body;
                FillCell(pixels, widthPx, column, _rows - 1 - row, color);
            }
        }

        _pixels.CopyTo(_bitmap.PixelBuffer);
        _bitmap.Invalidate();

        _matrix.Width = widthPx / _scale;
        _matrix.Height = heightPx / _scale;
        Canvas.SetLeft(_matrix, PlotLeft);
        Canvas.SetTop(_matrix, PlotTop);
        _canvas.Children.Add(_matrix);
    }

    /// <summary>Paints one cell, trimming its corners once cells are big enough for that to show.</summary>
    private void FillCell(Span<uint> pixels, int stridePx, int column, int rowFromTop, uint color)
    {
        var size = _pitchPx - _gapPx;
        var left = column * _pitchPx;
        var top = rowFromTop * _pitchPx;
        var corner = size >= 7 ? 1 : 0;

        for (var y = 0; y < size; y++)
        {
            var trim = y == 0 || y == size - 1 ? corner : 0;
            pixels.Slice(((top + y) * stridePx) + left + trim, size - (2 * trim)).Fill(color);
        }
    }

    /// <summary>One BGRA pixel with premultiplied alpha, as WriteableBitmap stores it.</summary>
    private static uint Premultiply(Color color)
    {
        uint a = color.A;
        return (a << 24) | ((uint)(color.R * a / 255) << 16) | ((uint)(color.G * a / 255) << 8) | (uint)(color.B * a / 255);
    }

    private int ColumnAt(double temperatureC) =>
        Math.Clamp((int)(temperatureC / CurveMath.MaxTemperatureC * _columns), 0, _columns - 1);

    private void DrawAxisLabels()
    {
        var labelBrush = ThemeBrush("TextFillColorSecondaryBrush");

        for (var percentage = 0; percentage <= 100; percentage += 25)
        {
            AddLabel($"{percentage}%", 0, Y(percentage) - 8, AxisWidth - 8, TextAlignment.Right, labelBrush);
        }

        // End labels align to the plot's edges so they stay inside the control.
        const double labelWidth = 48;
        for (var temperature = 0; temperature <= 100; temperature += 20)
        {
            var x = X(temperature);
            var (left, alignment) = temperature switch
            {
                0 => (x, TextAlignment.Left),
                100 => (x - labelWidth, TextAlignment.Right),
                _ => (x - (labelWidth / 2), TextAlignment.Center),
            };
            AddLabel($"{temperature} °C", left, PlotTop + PlotHeight + 2, labelWidth, alignment, labelBrush);
        }
    }

    private void DrawOperatingLabel(double temperatureC, double percentage)
    {
        var brush = ThemeBrush("SystemFillColorCautionBrush");
        var column = ColumnAt(temperatureC);
        var cellWidth = _pitchPx / _scale;
        var columnLeft = PlotLeft + (column * cellWidth);
        var top = Y(percentage);

        // Curves rise with temperature, so the space up and to the left of the column is usually unlit.
        // Near the left edge the label goes to the right instead.
        const double labelWidth = 120;
        const double spacing = 6;
        var onLeft = columnLeft - spacing - labelWidth >= PlotLeft;
        AddLabel(
            $"Now {temperatureC:0} °C → {percentage:0}%",
            onLeft ? columnLeft - spacing - labelWidth : columnLeft + cellWidth + spacing,
            Math.Max(top - 8, PlotTop),
            labelWidth,
            onLeft ? TextAlignment.Right : TextAlignment.Left,
            brush);
    }

    private void DrawHandles(FanViewModel fan)
    {
        var accent = ThemeBrush("AccentFillColorDefaultBrush");
        var surface = ThemeBrush("SolidBackgroundFillColorBaseBrush");

        foreach (var point in fan.Points)
        {
            var selected = ReferenceEquals(point, fan.SelectedPoint);
            var size = selected ? SelectedHandleSize : HandleSize;
            var handle = new Rectangle
            {
                Width = size,
                Height = size,
                RadiusX = 2,
                RadiusY = 2,
                Fill = selected ? surface : accent,
                Stroke = selected ? accent : surface,
                StrokeThickness = selected ? 3 : 2,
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
        if (Fan is not { } fan || e.OriginalSource is FrameworkElement { Tag: CurvePointViewModel }) return;

        var position = e.GetPosition(_canvas);
        if (position.X < PlotLeft || position.X > PlotLeft + PlotWidth || position.Y < PlotTop || position.Y > PlotTop + PlotHeight)
        {
            return;
        }

        fan.AddPointAt(TemperatureAt(position.X), PercentageAt(position.Y));
        e.Handled = true;
    }

    private static Color WithAlpha(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Min(255, Math.Round(color.A * opacity)), color.R, color.G, color.B);

    private static Color ThemeColor(string key) =>
        ThemeBrush(key) is SolidColorBrush brush ? brush.Color : Colors.Gray;

    private static Brush ThemeBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Colors.Gray);
}
