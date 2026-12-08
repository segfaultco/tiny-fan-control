using System;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// Interactive plot of a drafted fan curve, drawn as a dot matrix: each column of square cells is a slice of
/// temperature, lit up to the fan speed the curve gives there. Drag a handle to move a point, double-click empty
/// space to add one. The column at the sensor's current temperature is highlighted. Fans that don't run the curve as
/// drawn (levels, a firmware table, boost) are overlaid on it. Disabling the control fades it and ignores input.
/// </summary>
/// <remarks>
/// The matrix can hold thousands of cells, so it is painted into one bitmap at the screen's pixel density
/// instead of being built from shapes. Cell pitch and gap are whole device pixels, which keeps cells crisp.
/// </remarks>
public sealed partial class CurveChart : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve),
        typeof(CurveViewModel),
        typeof(CurveChart),
        new PropertyMetadata(null, (d, e) => ((CurveChart)d).OnCurveSet((CurveViewModel?)e.OldValue)));

    private const double HandleSize = 12;
    private const double SelectedHandleSize = 16;
    private const double AxisWidth = 36;
    private const double AxisHeight = 18;
    private const double EdgePadding = 8;
    private const double AxisTitleHeight = 16;
    private const double MarkerSize = 6;

    /// <summary>Distance from one cell to the next, and the empty space between them, in DIPs.</summary>
    private const double CellPitch = 10;
    private const double CellGap = 2.5;

    /// <summary>The temperatures named under the plot, whose ends are 32 and 212 °F.</summary>
    private static readonly int[] CelsiusLabels = [0, 20, 40, 60, 80, 100];
    private static readonly int[] FahrenheitLabels = [40, 80, 120, 160, 200];

    private const double DisabledOpacity = 0.35;

    /// <summary>The new-curve sweep; it waits for the wizard to finish closing.</summary>
    private static readonly TimeSpan RevealDuration = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(150);

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Image _matrix = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private WriteableBitmap? _bitmap;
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
            Subscribe(Curve);
        };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is { } root) root.Changed -= OnXamlRootChanged;
            Unsubscribe(Curve);
        };
    }

    public CurveViewModel? Curve
    {
        get => (CurveViewModel?)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    // Snapped to device pixels so the bitmap lands on whole pixels.
    private double PlotLeft => Math.Round(AxisWidth * _scale) / _scale;

    private double PlotTop => Math.Round(TopMargin * _scale) / _scale;

    /// <summary>Space above the plot: the edge, plus a line for a boost curve's y-axis title.</summary>
    private double TopMargin => EdgePadding + (Curve is { BoostLimits.Count: > 0 } ? AxisTitleHeight : 0);

    private double PlotWidth => _columns * _pitchPx / _scale;

    private double PlotHeight => _rows * _pitchPx / _scale;

    /// <summary>Still shows the curve while disabled, faded, so it's clear what would apply when enabled.</summary>
    private void ApplyEnabledState()
    {
        Opacity = IsEnabled ? 1 : DisabledOpacity;
        _canvas.IsHitTestVisible = IsEnabled;
    }

    private void OnCurveSet(CurveViewModel? oldCurve)
    {
        _dragged = null;
        Unsubscribe(oldCurve);
        if (IsLoaded) Subscribe(Curve);
        Redraw();
    }

    private void Subscribe(CurveViewModel? curve)
    {
        if (curve is null) return;
        curve.CurveChanged -= OnCurveChanged;
        curve.CurveChanged += OnCurveChanged;
        Redraw();
    }

    private void Unsubscribe(CurveViewModel? curve)
    {
        if (curve is not null) curve.CurveChanged -= OnCurveChanged;
    }

    /// <summary>
    /// A service refresh or a single drag step raises <see cref="CurveViewModel.CurveChanged"/> several times; redraw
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
        var heightPx = (_canvas.ActualHeight - AxisHeight - TopMargin) * _scale;

        // The last cell needs no trailing gap.
        _columns = Math.Max(0, (int)((widthPx + _gapPx) / _pitchPx));
        _rows = Math.Max(0, (int)((heightPx + _gapPx) / _pitchPx));
    }

    private void Redraw()
    {
        UpdateLayoutMetrics();
        var curve = Curve is { } current && _columns >= 4 && _rows >= 4 ? current : null;
        var operating = curve?.OperatingPoint;
        var key = curve is null ? null : DrawKey(curve, operating);

        // Most refreshes change nothing shown: the reading moved within the same degree and column.
        if (key == _drawnKey) return;
        _drawnKey = key;
        _canvas.Children.Clear();
        if (curve is null) return;

        DrawMatrix(curve, operating);
        DrawOverlay(curve);
        DrawBoostAxis(curve);
        DrawAxisLabels();

        if (operating is { } now) DrawOperatingLabel(now.TemperatureC, now.Percentage);

        DrawHandles(curve);

        if (curve.TakeReveal() && Motion.IsEnabled) PlayReveal();
    }

    /// <summary>
    /// A new curve's first appearance: the lit cells sweep in from cold to hot and each point lands as the sweep
    /// reaches it. Runs on the compositor, so dragging a point mid-sweep is never held up.
    /// </summary>
    private void PlayReveal()
    {
        var matrix = ElementCompositionPreview.GetElementVisual(_matrix);
        var compositor = matrix.Compositor;
        var width = (float)_matrix.Width;

        // Ease-out quadratic, so a point's landing time can be found from where it sits.
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.46f), new Vector2(0.45f, 0.94f));
        var clip = compositor.CreateInsetClip(0, 0, width, 0);
        matrix.Clip = clip;
        var sweep = compositor.CreateScalarKeyFrameAnimation();
        sweep.InsertKeyFrame(0, width);
        sweep.InsertKeyFrame(1, 0, easing);
        sweep.Duration = RevealDuration;
        sweep.DelayTime = RevealDelay;
        sweep.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        clip.StartAnimation(nameof(InsetClip.RightInset), sweep);

        foreach (var child in _canvas.Children)
        {
            if (child is not Rectangle { Tag: CurvePointViewModel } handle) continue;

            var progress = Math.Clamp((Canvas.GetLeft(handle) + (handle.Width / 2) - PlotLeft) / PlotWidth, 0, 1);
            var reached = 1 - Math.Sqrt(1 - progress);
            var land = compositor.CreateScalarKeyFrameAnimation();
            land.InsertKeyFrame(0, 0);
            land.InsertKeyFrame(1, 1);
            land.Duration = TimeSpan.FromMilliseconds(160);
            land.DelayTime = RevealDelay + (RevealDuration * reached);
            land.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            ElementCompositionPreview.GetElementVisual(handle).StartAnimation(nameof(Visual.Opacity), land);
        }
    }

#if DEBUG
    /// <summary>
    /// Debug snapshots only: shows the reveal stopped at <paramref name="progress"/> (0 to 1 of its duration), drawn
    /// with XAML clip and opacity, which a RenderTargetBitmap captures where compositor animations are skipped.
    /// </summary>
    internal void DebugFreezeReveal(double progress)
    {
        var swept = 1 - ((1 - progress) * (1 - progress));
        _matrix.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, _matrix.Width * swept, _matrix.Height) };

        foreach (var child in _canvas.Children)
        {
            if (child is not Rectangle { Tag: CurvePointViewModel } handle) continue;

            var position = Math.Clamp((Canvas.GetLeft(handle) + (handle.Width / 2) - PlotLeft) / PlotWidth, 0, 1);
            handle.Opacity = swept >= position ? 1 : 0;
        }
    }
#endif

    /// <summary>Everything the drawing depends on, as one comparable value.</summary>
    private string DrawKey(CurveViewModel curve, (double TemperatureC, double Percentage)? operating)
    {
        var selected = curve.SelectedPoint is { } point ? curve.Points.IndexOf(point) : -1;
        var key = new StringBuilder(96).Append(
            CultureInfo.InvariantCulture,
            $"{_scale}|{_columns}x{_rows}|{ActualTheme}|{Temperatures.Unit}|{curve.Id}|{selected}");

        foreach (var p in curve.Points)
        {
            key.Append(CultureInfo.InvariantCulture, $"|{p.TemperatureC},{p.Percentage}");
        }

        // The fans' modes can change the overlay and boost limit without the points moving.
        if (curve.Overlay is { } overlay)
        {
            key.Append(CultureInfo.InvariantCulture, $"|{overlay.Kind}|{overlay.Caption}");
            foreach (var (temperatureC, percentage) in overlay.Points)
            {
                key.Append(CultureInfo.InvariantCulture, $"|{temperatureC},{percentage}");
            }
        }

        foreach (var limit in curve.BoostLimits)
        {
            key.Append(CultureInfo.InvariantCulture, $"|{limit.Percent},{limit.Label}");
        }

        // The label shows whole numbers, so finer movement of the reading changes nothing on screen.
        if (operating is { } now)
        {
            key.Append(CultureInfo.InvariantCulture, $"|now {Temperatures.ToShown(now.TemperatureC):0},{now.Percentage:0},{ColumnAt(now.TemperatureC)}");
        }

        return key.ToString();
    }

    private unsafe void DrawMatrix(CurveViewModel curve, (double TemperatureC, double Percentage)? operating)
    {
        var widthPx = (_columns * _pitchPx) - _gapPx;
        var heightPx = (_rows * _pitchPx) - _gapPx;

        // Gaps and trimmed corners are never painted, so the buffer only needs to start clean, and a new one does.
        if (_bitmap is null || _bitmap.PixelWidth != widthPx || _bitmap.PixelHeight != heightPx || _bitmapPitchPx != _pitchPx)
        {
            _bitmap = new WriteableBitmap(widthPx, heightPx);
            _bitmapPitchPx = _pitchPx;
            _matrix.Source = _bitmap;
        }

        var accent = ThemeColor("AccentFillColorDefaultBrush");
        var caution = ThemeColor("SystemFillColorCautionBrush");
        var idle = ThemeColor("DividerStrokeColorDefaultBrush");
        (uint Cap, uint Body, uint Off) normal = (Premultiply(accent), Premultiply(WithAlpha(accent, 0.55)), Premultiply(idle));
        (uint Cap, uint Body, uint Off) highlighted = (Premultiply(caution), Premultiply(WithAlpha(caution, 0.55)), Premultiply(WithAlpha(idle, 2)));

        // Painted in place: a copy to paint into would double the megabytes this bitmap takes.
        if (!WindowsRuntimeMarshal.TryGetDataUnsafe(_bitmap.PixelBuffer, out var data)) return;
        var pixels = new Span<uint>((void*)data, widthPx * heightPx);
        var points = curve.DraftPoints();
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
        var temperatures = Temperatures.Unit == TemperatureUnit.Fahrenheit ? FahrenheitLabels : CelsiusLabels;
        foreach (var temperature in temperatures)
        {
            var temperatureC = Temperatures.FromShown(temperature);
            var x = X(temperatureC);
            var (left, alignment) = temperatureC switch
            {
                <= CurveMath.MinTemperatureC => (x, TextAlignment.Left),
                >= CurveMath.MaxTemperatureC => (x - labelWidth, TextAlignment.Right),
                _ => (x - (labelWidth / 2), TextAlignment.Center),
            };
            AddLabel($"{temperature} {Temperatures.Symbol}", left, PlotTop + PlotHeight + 2, labelWidth, alignment, labelBrush);
        }
    }

    /// <summary>
    /// How the fans that follow the curve really run, drawn over the matrix. Nothing here takes pointer input, so the
    /// handles stay draggable.
    /// </summary>
    private void DrawOverlay(CurveViewModel curve)
    {
        if (curve.Overlay is not { } overlay) return;

        var brush = ThemeBrush("SystemFillColorSuccessBrush");
        var surface = ThemeBrush("SolidBackgroundFillColorBaseBrush");

        // A firmware table is a thin line through its markers; a level fan's staircase is drawn heavier.
        var line = new Polyline
        {
            Stroke = brush,
            StrokeThickness = overlay.Kind == CurveOverlayKind.Levels ? 2.5 : 1.5,
            IsHitTestVisible = false,
        };
        foreach (var (temperatureC, percentage) in overlay.Points)
        {
            line.Points.Add(new Windows.Foundation.Point(X(temperatureC), Y(percentage)));
        }

        _canvas.Children.Add(line);

        if (overlay.Kind == CurveOverlayKind.FirmwareTable)
        {
            foreach (var (temperatureC, percentage) in overlay.Points)
            {
                var marker = new Ellipse
                {
                    Width = MarkerSize,
                    Height = MarkerSize,
                    Fill = brush,
                    Stroke = surface,
                    StrokeThickness = 1.5,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(marker, X(temperatureC) - (MarkerSize / 2));
                Canvas.SetTop(marker, Y(percentage) - (MarkerSize / 2));
                _canvas.Children.Add(marker);
            }
        }

        // Curves rise with temperature, so the top-left of the plot is usually unlit and the caption stays readable.
        AddLabel(overlay.Caption, PlotLeft + 6, PlotTop + 4, PlotWidth - 12, TextAlignment.Left, ThemeBrush("TextFillColorSecondaryBrush"));
    }

    /// <summary>
    /// A boost curve's y axis is the boost over what the firmware runs, so it is titled, and the most each fan can add
    /// is marked.
    /// </summary>
    private void DrawBoostAxis(CurveViewModel curve)
    {
        if (curve.BoostLimits.Count == 0) return;

        var labelBrush = ThemeBrush("TextFillColorSecondaryBrush");
        AddLabel("Boost over auto", 0, 0, PlotLeft + PlotWidth, TextAlignment.Left, labelBrush);

        const double labelWidth = 200;
        for (var i = 0; i < curve.BoostLimits.Count; i++)
        {
            var limit = curve.BoostLimits[i];
            var y = Y(limit.Percent);
            _canvas.Children.Add(new Line
            {
                X1 = PlotLeft,
                X2 = PlotLeft + PlotWidth,
                Y1 = y,
                Y2 = y,
                Stroke = labelBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false,
            });

            // Boost curves rise with temperature, so the left end is usually unlit. The highest limit is labelled above
            // its line and the others below theirs, so two close limits don't overlap.
            var labelY = i == curve.BoostLimits.Count - 1 ? y - 16 : y + 1;
            AddLabel(limit.Label, PlotLeft + 6, labelY, labelWidth, TextAlignment.Left, labelBrush);
        }
    }

    private void DrawOperatingLabel(double temperatureC, double percentage)
    {
        var brush = ThemeBrush("SystemFillColorCautionBrush");
        var column = ColumnAt(temperatureC);
        var cellWidth = _pitchPx / _scale;
        var columnLeft = PlotLeft + (column * cellWidth);
        var top = Y(percentage);

        // Curves rise with temperature, so the space up and to the left of the column is usually unlit. The label sits
        // wholly above the lit cells, so a flat stretch of curve doesn't run under it. Near the left edge it goes to
        // the right instead.
        const double labelWidth = 120;
        const double labelHeight = 16;
        const double spacing = 6;
        var onLeft = columnLeft - spacing - labelWidth >= PlotLeft;
        AddLabel(
            $"Now {Format.Temperature(temperatureC)} → {percentage:0}%",
            onLeft ? columnLeft - spacing - labelWidth : columnLeft + cellWidth + spacing,
            Math.Max(top - labelHeight - 2, PlotTop),
            labelWidth,
            onLeft ? TextAlignment.Right : TextAlignment.Left,
            brush);
    }

    private void DrawHandles(CurveViewModel curve)
    {
        var accent = ThemeBrush("AccentFillColorDefaultBrush");
        var surface = ThemeBrush("SolidBackgroundFillColorBaseBrush");

        foreach (var point in curve.Points)
        {
            var selected = ReferenceEquals(point, curve.SelectedPoint);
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
        if (sender is not FrameworkElement { Tag: CurvePointViewModel point } || Curve is not { } curve) return;

        var pointer = e.GetCurrentPoint(_canvas);
        if (pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !pointer.Properties.IsLeftButtonPressed) return;

        _dragged = point;
        _dragPointerId = e.Pointer.PointerId;
        _canvas.CapturePointer(e.Pointer);
        curve.SelectedPoint = point;
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragged is null || Curve is not { } curve || e.Pointer.PointerId != _dragPointerId) return;

        var position = e.GetCurrentPoint(_canvas).Position;
        curve.MovePoint(_dragged, TemperatureAt(position.X), PercentageAt(position.Y));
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
        if (Curve is not { } curve || e.OriginalSource is FrameworkElement { Tag: CurvePointViewModel }) return;

        var position = e.GetPosition(_canvas);
        if (position.X < PlotLeft || position.X > PlotLeft + PlotWidth || position.Y < PlotTop || position.Y > PlotTop + PlotHeight)
        {
            return;
        }

        curve.AddPointAt(TemperatureAt(position.X), PercentageAt(position.Y));
        e.Handled = true;
    }

    private static Color WithAlpha(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Min(255, Math.Round(color.A * opacity)), color.R, color.G, color.B);

    private Color ThemeColor(string key) =>
        ThemeBrush(key) is SolidColorBrush brush ? brush.Color : Colors.Gray;

    private Brush ThemeBrush(string key) => ThemeResources.Brush(this, key);
}
