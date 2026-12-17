using System;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;
using Windows.UI;
using WinRT;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// Interactive plot of a drafted fan curve, drawn as a dot matrix: each column of square cells is a slice of
/// temperature, lit up to the fan speed the curve gives there. Drag a handle to move a point, double-click empty
/// space to add one. The column at the sensor's current temperature is highlighted; around it, the columns the hysteresis
/// holds the fan speed over are flattened to that speed, quietly: the hysteresis is set beside its number box, not here.
/// A fan that runs the curve as a firmware table has that table overlaid on it, and a boost curve marks the most its fans
/// add; a level fan gets nothing extra. Disabling the control fades it and ignores input.
/// </summary>
/// <remarks>
/// The matrix can hold thousands of cells, so it is painted into one bitmap at the screen's pixel density
/// instead of being built from shapes. Cells and gaps are whole device pixels, which keeps cells crisp. The matrix spans
/// the control from edge to edge: the pixels that whole cells would leave over go one each to some of the columns.
/// </remarks>
public sealed partial class CurveChart : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve),
        typeof(CurveViewModel),
        typeof(CurveChart),
        new PropertyMetadata(null, (d, e) => ((CurveChart)d).OnCurveSet((CurveViewModel?)e.OldValue)));

    /// <summary>A point: its square, the ring that sets it apart from the cells, the core a selected one has, and how big it is to the pointer.</summary>
    private const double HandleSize = 18;
    private const double SelectedHandleSize = 22;
    private const double HandleRing = 2.5;
    private const double SelectedHandleCore = 8;
    private const double SelectedHandleGap = 2;
    private const double HandleHitSize = 24;
    private const double HandleRounding = 0.18;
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

    /// <summary>The bitmap's width goes in steps of this many pixels, so resizing the window doesn't make a new one for each.</summary>
    private const int BitmapStepPx = 128;

    private const double DisabledOpacity = 0.35;

    private const string CoolerBrushKey = "HysteresisCoolerBrush";
    private const string WarmerBrushKey = "HysteresisWarmerBrush";

    /// <summary>The new-curve sweep; it waits for the wizard to finish closing.</summary>
    private static readonly TimeSpan RevealDuration = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>The faint color a step of the held speed leaves behind: how strong it starts, and how long it takes to go.</summary>
    private const float StepWashOpacity = 0.14f;
    private static readonly TimeSpan StepWashDuration = TimeSpan.FromMilliseconds(900);

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Image _matrix = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Rectangle _wash = new() { IsHitTestVisible = false, Opacity = 0 };
    private readonly Canvas _staticLayer = new();
    private readonly TextBlock _operatingLabel = new()
    {
        Width = 120,
        FontSize = 11,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Brush _transparent = new SolidColorBrush(Colors.Transparent);
    private WriteableBitmap? _bitmap;
    private (int WidthPx, int PitchPx) _bitmapLayout;

    // Matrix layout in device pixels, recomputed on every redraw.
    private double _scale = 1;
    private int _pitchPx;
    private int _gapPx;
    private int _widthPx;
    private int _columns;
    private int _rows;

    /// <summary>Separated dirty keys so live temperature ticks skip static rebuilds and full bitmap repaints.</summary>
    private (double Scale, int WidthPx, int Rows, ElementTheme Theme, TemperatureUnit Unit, string CurveId, int PointsHash, int SelectedIndex, int OverlayHash, int BoostHash)? _staticKey;
    private (double Scale, int WidthPx, int Rows, ElementTheme Theme, string CurveId, int PointsHash, bool HasHold, double HoldCenter, double HoldHyst, double HoldPct)? _matrixBaseKey;
    private int _drawnOperatingColumn = -1;
    private int _drawnOperatingLit = -1;
    private (double ShownTemp, double Pct, int Column, double HoldLow, double HoldHigh, bool HasHold, TemperatureUnit Unit, ElementTheme Theme)? _drawnLabelKey;
    private bool _dirtyWhileHidden;

    private readonly DispatcherQueueHandler _queuedRedraw;
    private bool _redrawQueued;

    /// <summary>The point being dragged.</summary>
    private CurvePointViewModel? _dragged;
    private uint? _dragPointerId;
    private InputCursor? _cursor;

    /// <summary>The band last drawn, which tells a step of the held speed from any other redraw.</summary>
    private (string CurveId, HoldBand Hold)? _drawnHold;

    public CurveChart()
    {
        _queuedRedraw = Crash.Guard(() =>
        {
            _redrawQueued = false;
            Redraw();
        });
        _canvas.Children.Add(_matrix);
        _canvas.Children.Add(_wash);
        _canvas.Children.Add(_staticLayer);
        _canvas.Children.Add(_operatingLabel);
        Content = _canvas;
        _canvas.SizeChanged += (_, _) => Redraw();
        _canvas.PointerPressed += OnCanvasPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.PointerCanceled += OnPointerReleased;
        _canvas.PointerCaptureLost += (_, _) => EndDrag();
        _canvas.DoubleTapped += OnDoubleTapped;
        LostFocus += (_, _) => IsTabStop = false;
        ActualThemeChanged += (_, _) => Redraw();
        IsEnabledChanged += (_, _) => ApplyEnabledState();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => OnActivityChanged());
        Loaded += (_, _) =>
        {
            ApplyEnabledState();
            if (XamlRoot is { } root) root.Changed += OnXamlRootChanged;
            Motion.ActivityChanged += OnActivityChanged;
            Subscribe(Curve);
        };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is { } root) root.Changed -= OnXamlRootChanged;
            Motion.ActivityChanged -= OnActivityChanged;
            Unsubscribe(Curve);
        };
    }

    private void OnActivityChanged()
    {
        if (_dirtyWhileHidden && IsLoaded && Motion.IsWindowShown && Motion.IsEffectivelyVisible(this))
        {
            _dirtyWhileHidden = false;
            Redraw();
        }
    }

    public CurveViewModel? Curve
    {
        get => (CurveViewModel?)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    // Snapped to device pixels so the bitmap lands on whole pixels.
    private double PlotTop => Math.Round(TopMargin * _scale) / _scale;

    /// <summary>Space above the plot: the edge, plus a line for a boost curve's y-axis title.</summary>
    private double TopMargin => EdgePadding + (Curve is { BoostLimits.Count: > 0 } ? AxisTitleHeight : 0);

    private double PlotWidth => _widthPx / _scale;

    private double PlotHeight => _rows * _pitchPx / _scale;

    /// <summary>Still shows the curve while disabled, faded, so it's clear what would apply when enabled.</summary>
    private void ApplyEnabledState()
    {
        Opacity = IsEnabled ? 1 : DisabledOpacity;
        _canvas.IsHitTestVisible = IsEnabled;
    }

    private void OnCurveSet(CurveViewModel? oldCurve)
    {
        EndDrag();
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
        _redrawQueued = DispatcherQueue.TryEnqueue(_queuedRedraw);

        if (!_redrawQueued) Redraw();
    }

    // A DPI change moves the window to a different pixel grid.
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(sender.RasterizationScale - _scale) > 0.001) Redraw();
    }

    private double X(double temperatureC) => temperatureC / CurveMath.MaxTemperatureC * PlotWidth;

    private double Y(double percentage) => PlotTop + ((100 - percentage) / 100 * PlotHeight);

    private double TemperatureAt(double x) => x / PlotWidth * CurveMath.MaxTemperatureC;

    private double PercentageAt(double y) => 100 - ((y - PlotTop) / PlotHeight * 100);

    /// <summary>
    /// Fits as many whole rows as the space allows, and the columns that fill its width at nearest to their usual size.
    /// </summary>
    private void UpdateLayoutMetrics()
    {
        _scale = XamlRoot?.RasterizationScale ?? 1;
        _pitchPx = Math.Max(4, (int)Math.Round(CellPitch * _scale));
        _gapPx = Math.Clamp((int)Math.Round(CellGap * _scale), 1, _pitchPx - 2);

        _widthPx = (int)Math.Round(_canvas.ActualWidth * _scale);
        var heightPx = (_canvas.ActualHeight - AxisHeight - TopMargin) * _scale;

        // The last cell needs no trailing gap.
        _columns = (int)Math.Round((double)(_widthPx + _gapPx) / _pitchPx);
        _rows = Math.Max(0, (int)((heightPx + _gapPx) / _pitchPx));
    }

    private void Redraw()
    {
        if (!IsLoaded || (!DebugSnapshot.IsRequested && (!Motion.IsWindowShown || !Motion.IsEffectivelyVisible(this))))
        {
            _dirtyWhileHidden = true;
            return;
        }

        _dirtyWhileHidden = false;
        UpdateLayoutMetrics();
        var curve = Curve is { } current && _columns >= 4 && _rows >= 4 ? current : null;
        if (curve is null)
        {
            if (_staticKey is not null || _matrixBaseKey is not null)
            {
                _staticKey = null;
                _matrixBaseKey = null;
                _drawnOperatingColumn = -1;
                _drawnOperatingLit = -1;
                _drawnLabelKey = null;
                _drawnHold = null;
                _staticLayer.Children.Clear();
                _matrix.Visibility = Visibility.Collapsed;
                _operatingLabel.Visibility = Visibility.Collapsed;
                _wash.Opacity = 0;
            }

            return;
        }

        _matrix.Visibility = Visibility.Visible;
        var operating = curve.OperatingPoint;
        var hold = curve.Hold is { IsOff: false } band ? band : null;
        var pointsHash = ComputePointsHash(curve);
        var selectedIndex = curve.SelectedPoint is { } selectedPoint ? curve.Points.IndexOf(selectedPoint) : -1;
        var overlayHash = ComputeOverlayHash(curve);
        var boostHash = ComputeBoostHash(curve);

        var nextMatrixBase = (
            _scale,
            _widthPx,
            _rows,
            ActualTheme,
            curve.Id,
            pointsHash,
            hold is not null,
            hold is not null ? Math.Round(hold.CenterC, 1) : 0d,
            hold is not null ? Math.Round(hold.HysteresisC, 2) : 0d,
            hold is not null ? Math.Round(hold.Percentage) : 0d);

        var operatingColumn = operating is { } now ? ColumnAt(now.TemperatureC) : -1;
        var operatingLit = operating is { } nowPct ? LitRows(nowPct.Percentage) : -1;

        var matrixBaseChanged = nextMatrixBase != _matrixBaseKey;
        if (matrixBaseChanged)
        {
            DrawMatrix(curve, operating, hold, fullRedraw: true, oldOperatingColumn: -1);
            _matrixBaseKey = nextMatrixBase;
            _drawnOperatingColumn = operatingColumn;
            _drawnOperatingLit = operatingLit;
        }
        else if (operatingColumn != _drawnOperatingColumn || operatingLit != _drawnOperatingLit)
        {
            DrawMatrix(curve, operating, hold, fullRedraw: false, oldOperatingColumn: _drawnOperatingColumn);
            _drawnOperatingColumn = operatingColumn;
            _drawnOperatingLit = operatingLit;
        }

        DrawStep(curve, hold);

        var nextStaticKey = (_scale, _widthPx, _rows, ActualTheme, Temperatures.Unit, curve.Id, pointsHash, selectedIndex, overlayHash, boostHash);
        if (nextStaticKey != _staticKey)
        {
            _staticKey = nextStaticKey;
            _staticLayer.Children.Clear();
            DrawOverlay(curve);
            DrawBoostAxis(curve);
            DrawAxisLabels();
            DrawHandles(curve);
        }

        if (operating is { } currentNow)
        {
            DrawOperatingLabel(currentNow.TemperatureC, currentNow.Percentage, hold);
        }
        else if (_operatingLabel.Visibility != Visibility.Collapsed)
        {
            _operatingLabel.Visibility = Visibility.Collapsed;
            _drawnLabelKey = null;
        }

        _drawnHold = hold is null ? null : (curve.Id, hold);

        if (curve.TakeReveal() && Motion.IsEnabled) PlayReveal();
    }

    private static int ComputePointsHash(CurveViewModel curve)
    {
        var hash = new HashCode();
        hash.Add(curve.Points.Count);
        for (var i = 0; i < curve.Points.Count; i++)
        {
            var p = curve.Points[i];
            hash.Add(p.TemperatureC);
            hash.Add(p.Percentage);
        }

        return hash.ToHashCode();
    }

    private static int ComputeOverlayHash(CurveViewModel curve)
    {
        if (curve.Overlay is not { } overlay) return 0;
        var hash = new HashCode();
        hash.Add(overlay.Points.Count);
        for (var i = 0; i < overlay.Points.Count; i++)
        {
            var (t, p) = overlay.Points[i];
            hash.Add(t);
            hash.Add(p);
        }

        return hash.ToHashCode();
    }

    private static int ComputeBoostHash(CurveViewModel curve)
    {
        var hash = new HashCode();
        hash.Add(curve.BoostLimits.Count);
        for (var i = 0; i < curve.BoostLimits.Count; i++)
        {
            var limit = curve.BoostLimits[i];
            hash.Add(limit.Percent);
            hash.Add(limit.Label, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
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

        foreach (var child in _staticLayer.Children)
        {
            if (child is not Grid { Tag: CurvePointViewModel } handle) continue;

            var progress = Math.Clamp((Canvas.GetLeft(handle) + (handle.Width / 2)) / _matrix.Width, 0, 1);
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

        foreach (var child in _staticLayer.Children)
        {
            if (child is not Grid { Tag: CurvePointViewModel } handle) continue;

            var position = Math.Clamp((Canvas.GetLeft(handle) + (handle.Width / 2)) / _matrix.Width, 0, 1);
            handle.Opacity = swept >= position ? 1 : 0;
        }
    }
#endif

    private unsafe void DrawMatrix(CurveViewModel curve, (double TemperatureC, double Percentage)? operating, HoldBand? hold, bool fullRedraw, int oldOperatingColumn)
    {
        var heightPx = (_rows * _pitchPx) - _gapPx;

        var stridePx = (_widthPx + BitmapStepPx - 1) / BitmapStepPx * BitmapStepPx;
        if (_bitmap is null || _bitmap.PixelWidth != stridePx || _bitmap.PixelHeight != heightPx)
        {
            _matrix.Source = _bitmap = new WriteableBitmap(stridePx, heightPx);
            fullRedraw = true;
        }

        var accent = ThemeColor("AccentFillColorDefaultBrush");
        var caution = ThemeColor("SystemFillColorCautionBrush");
        var idle = ThemeColor("DividerStrokeColorDefaultBrush");
        (uint Cap, uint Body, uint Off) normal = (Premultiply(accent), Premultiply(WithAlpha(accent, 0.55)), Premultiply(idle));
        (uint Cap, uint Body, uint Off) highlighted = (Premultiply(caution), Premultiply(WithAlpha(caution, 0.55)), Premultiply(WithAlpha(idle, 2)));

        // Held columns keep the curve's color a shade quieter, so the band reads as part of the curve, not laid over it.
        // Where holding differs from the curve, the cells take a faint cast of the side it errs to.
        (uint Cap, uint Body, uint Off) held = (Premultiply(WithAlpha(accent, 0.8)), Premultiply(WithAlpha(accent, 0.4)), normal.Off);
        var withheld = Premultiply(WithAlpha(ThemeColor(WarmerBrushKey), 0.3));
        var kept = Premultiply(WithAlpha(ThemeColor(CoolerBrushKey), 0.5));

        // Painted in place: a copy to paint into would double the megabytes this bitmap takes.
        if (!WindowsRuntimeMarshal.TryGetDataUnsafe(_bitmap.PixelBuffer, out var data)) return;
        var pixels = new Span<uint>((void*)data, stridePx * heightPx);

        // Gaps, trimmed corners and what is right of the matrix are never painted, so cells that moved would stay.
        if (_bitmapLayout != (_widthPx, _pitchPx))
        {
            pixels.Clear();
            _bitmapLayout = (_widthPx, _pitchPx);
            fullRedraw = true;
        }

        var points = curve.DraftPoints();
        var operatingColumn = operating is { } now ? ColumnAt(now.TemperatureC) : -1;

        void PaintColumn(Span<uint> targetPixels, int column)
        {
            if (column < 0 || column >= _columns) return;

            // Each column shows the curve at the temperature in its middle.
            var temperature = (column + 0.5) / _columns * CurveMath.MaxTemperatureC;
            var percentage = points.Length > 0 ? CurveMath.Evaluate(points, temperature) : 0;
            var onCurve = LitRows(percentage);
            var isNow = column == operatingColumn;
            var isHeld = !isNow && hold is not null && hold.Holds(temperature);
            var lit = isNow ? LitRows(operating!.Value.Percentage) : isHeld ? LitRows(hold!.Percentage) : onCurve;
            var colors = isNow ? highlighted : isHeld ? held : normal;
            var left = ColumnLeftPx(column);
            var width = ColumnLeftPx(column + 1) - _gapPx - left;

            for (var row = 0; row < _rows; row++)
            {
                // Row 0 is the bottom of the chart.
                var color = row >= lit ? colors.Off : row == lit - 1 ? colors.Cap : colors.Body;

                // What holding costs or saves: speed the curve asks for and doesn't get, or gets and doesn't ask for.
                if (isHeld)
                {
                    if (row >= lit && row < onCurve) color = withheld;
                    else if (row < lit && row >= onCurve) color = kept;
                }

                FillCell(targetPixels, stridePx, left, width, _rows - 1 - row, color);
            }
        }

        if (fullRedraw)
        {
            for (var column = 0; column < _columns; column++) PaintColumn(pixels, column);
        }
        else
        {
            if (oldOperatingColumn != operatingColumn) PaintColumn(pixels, oldOperatingColumn);
            PaintColumn(pixels, operatingColumn);
        }

        _bitmap.Invalidate();

        _matrix.Width = stridePx / _scale;
        _matrix.Height = heightPx / _scale;
        Canvas.SetTop(_matrix, PlotTop);
    }

    /// <summary>Paints one cell, trimming its corners once cells are big enough for that to show.</summary>
    private void FillCell(Span<uint> pixels, int stridePx, int left, int width, int rowFromTop, uint color)
    {
        var size = _pitchPx - _gapPx;
        var top = rowFromTop * _pitchPx;
        var corner = size >= 7 ? 1 : 0;

        for (var y = 0; y < size; y++)
        {
            var trim = y == 0 || y == size - 1 ? corner : 0;
            pixels.Slice(((top + y) * stridePx) + left + trim, width - (2 * trim)).Fill(color);
        }
    }

    /// <summary>One BGRA pixel with premultiplied alpha, as WriteableBitmap stores it.</summary>
    private static uint Premultiply(Color color)
    {
        uint a = color.A;
        return (a << 24) | ((uint)(color.R * a / 255) << 16) | ((uint)(color.G * a / 255) << 8) | (uint)(color.B * a / 255);
    }

    /// <summary>Where a column's cells start; the one after the last, a gap past the matrix's right edge.</summary>
    private int ColumnLeftPx(int column) => (int)Math.Round((double)column * (_widthPx + _gapPx) / _columns);

    private int LitRows(double percentage) => (int)Math.Round(percentage / 100 * _rows);

    private int ColumnAt(double temperatureC) =>
        Math.Clamp((int)(temperatureC / CurveMath.MaxTemperatureC * _columns), 0, _columns - 1);

    private void DrawAxisLabels()
    {
        var labelBrush = ThemeBrush("TextFillColorSecondaryBrush");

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
    /// The table a fan that runs the curve in firmware is given, drawn over the matrix as a thin line through its markers.
    /// Nothing here takes pointer input, so the handles stay draggable.
    /// </summary>
    private void DrawOverlay(CurveViewModel curve)
    {
        if (curve.Overlay is not { } overlay) return;

        var brush = ThemeBrush("SystemFillColorSuccessBrush");
        var surface = ThemeBrush("SolidBackgroundFillColorBaseBrush");

        var line = new Polyline
        {
            Stroke = brush,
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
        };
        foreach (var (temperatureC, percentage) in overlay.Points)
        {
            line.Points.Add(new Windows.Foundation.Point(X(temperatureC), Y(percentage)));
        }

        _staticLayer.Children.Add(line);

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
            _staticLayer.Children.Add(marker);
        }
    }

    /// <summary>
    /// A boost curve's y axis is the boost over what the firmware runs, so it is titled, and the most each fan can add
    /// is marked.
    /// </summary>
    private void DrawBoostAxis(CurveViewModel curve)
    {
        if (curve.BoostLimits.Count == 0) return;

        var labelBrush = ThemeBrush("TextFillColorSecondaryBrush");
        AddLabel("Boost over auto", 0, 0, PlotWidth, TextAlignment.Left, labelBrush);

        const double labelWidth = 200;
        for (var i = 0; i < curve.BoostLimits.Count; i++)
        {
            var limit = curve.BoostLimits[i];
            var y = Y(limit.Percent);
            _staticLayer.Children.Add(new Line
            {
                X1 = 0,
                X2 = PlotWidth,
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
            AddLabel(limit.Label, 6, labelY, labelWidth, TextAlignment.Left, labelBrush);
        }
    }

    /// <summary>
    /// When the service just took the fans to another speed, a faint wash of the way it went, over where the band was and
    /// now is. A draft's band moves with every reading and every edit, which is no step.
    /// </summary>
    private void DrawStep(CurveViewModel curve, HoldBand? hold)
    {
        if (hold is null || curve.IsDirty || !Motion.IsEnabled || DebugSnapshot.IsRequested) return;
        if (_drawnHold is not { } drawn || drawn.CurveId != curve.Id || drawn.Hold.HysteresisC != hold.HysteresisC) return;

        var change = Math.Round(hold.Percentage) - Math.Round(drawn.Hold.Percentage);
        if (change == 0 || drawn.Hold.CenterC == hold.CenterC) return;

        var left = X(Math.Clamp(Math.Min(hold.LowC, drawn.Hold.LowC), CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC));
        var right = X(Math.Clamp(Math.Max(hold.HighC, drawn.Hold.HighC), CurveMath.MinTemperatureC, CurveMath.MaxTemperatureC));
        _wash.Width = right - left;
        _wash.Height = PlotHeight;
        _wash.Fill = ThemeBrush(change > 0 ? WarmerBrushKey : CoolerBrushKey);
        Canvas.SetLeft(_wash, left);
        Canvas.SetTop(_wash, PlotTop);

        var visual = ElementCompositionPreview.GetElementVisual(_wash);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, StepWashOpacity);
        fade.InsertKeyFrame(1, 0, Motion.EaseOut(visual.Compositor));
        fade.Duration = StepWashDuration;
        visual.StartAnimation(nameof(Visual.Opacity), fade);
    }

    private void DrawOperatingLabel(double temperatureC, double percentage, HoldBand? hold)
    {
        var column = ColumnAt(temperatureC);
        var shownTemp = Math.Round(Temperatures.ToShown(temperatureC));
        var shownPct = Math.Round(percentage);
        var nextKey = (shownTemp, shownPct, column, hold?.LowC ?? 0d, hold?.HighC ?? 0d, hold is not null, Temperatures.Unit, ActualTheme);
        if (nextKey == _drawnLabelKey && _operatingLabel.Visibility == Visibility.Visible) return;
        _drawnLabelKey = nextKey;

        var columnLeft = ColumnLeftPx(column) / _scale;
        var columnRight = ColumnLeftPx(column + 1) / _scale;
        var top = Y(percentage);

        if (hold is not null)
        {
            // Clear of the held columns, whose tinted cells can rise above the reading's.
            columnLeft = Math.Min(columnLeft, X(hold.LowC));
            columnRight = Math.Max(columnRight, X(hold.HighC));
        }

        // Curves rise with temperature, so the space up and to the left of the column is usually unlit. The label sits
        // wholly above the lit cells, so a flat stretch of curve doesn't run under it. Near the left edge it goes to
        // the right instead.
        const double labelWidth = 120;
        const double labelHeight = 16;
        const double spacing = 6;
        var onLeft = columnLeft - spacing - labelWidth >= 0;

        _operatingLabel.Text = $"Now {Format.Temperature(temperatureC)} → {percentage:0}%";
        _operatingLabel.Foreground = ThemeBrush("SystemFillColorCautionBrush");
        _operatingLabel.TextAlignment = onLeft ? TextAlignment.Right : TextAlignment.Left;
        Canvas.SetLeft(_operatingLabel, onLeft ? columnLeft - spacing - labelWidth : columnRight + spacing);
        Canvas.SetTop(_operatingLabel, Math.Max(top - labelHeight - 2, PlotTop));
        _operatingLabel.Visibility = Visibility.Visible;
    }

    private void DrawHandles(CurveViewModel curve)
    {
        var accent = ThemeBrush("AccentFillColorDefaultBrush");
        var surface = ThemeBrush("SolidBackgroundFillColorBaseBrush");

        // The accent's own lighter or darker shade: part of the curve, yet not one of its cells.
        var knob = ThemeBrush("AccentTextFillColorPrimaryBrush");

        foreach (var point in curve.Points)
        {
            var selected = ReferenceEquals(point, curve.SelectedPoint);
            var size = selected ? SelectedHandleSize : HandleSize;
            var handle = new Grid
            {
                Width = HandleHitSize,
                Height = HandleHitSize,
                Background = _transparent,
                Tag = point,
                // Lets a touch drag move the point instead of scrolling the page.
                ManipulationMode = ManipulationModes.All,
            };
            handle.Children.Add(Square(size, surface));
            handle.Children.Add(Square(size - (2 * HandleRing), knob));
            if (selected)
            {
                handle.Children.Add(Square(SelectedHandleCore + (2 * SelectedHandleGap), surface));
                handle.Children.Add(Square(SelectedHandleCore, accent));
            }

            ToolTipService.SetToolTip(handle, point.Label);
            handle.PointerPressed += OnHandlePressed;

            // Inside the chart's edges at 0 and 100 °C, so nothing sticks out past the rest of the page.
            var x = Math.Clamp(X(point.TemperatureC), size / 2, PlotWidth - (size / 2));
            Canvas.SetLeft(handle, x - (HandleHitSize / 2));
            Canvas.SetTop(handle, Y(point.Percentage) - (HandleHitSize / 2));
            _staticLayer.Children.Add(handle);
        }
    }

    /// <summary>Centered in its handle, which takes the pointer for it.</summary>
    private static Rectangle Square(double size, Brush brush) => new()
    {
        Width = size,
        Height = size,
        // In proportion, so squares inside one another look alike.
        RadiusX = size * HandleRounding,
        RadiusY = size * HandleRounding,
        Fill = brush,
        IsHitTestVisible = false,
    };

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
        _staticLayer.Children.Add(label);
    }

    private void OnHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CurvePointViewModel point } || Curve is not { } curve) return;

        var pointer = e.GetCurrentPoint(_canvas);
        if (pointer.PointerDeviceType == PointerDeviceType.Mouse && !pointer.Properties.IsLeftButtonPressed) return;

        _dragged = point;
        _dragPointerId = e.Pointer.PointerId;
        _canvas.CapturePointer(e.Pointer);
        curve.SelectedPoint = point;
        e.Handled = true;
    }

    /// <summary>
    /// A press that no point took lets go of the selected point, once a box its value is being typed in has
    /// lost the focus, which is when it commits.
    /// </summary>
    private void OnCanvasPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Curve is not { SelectedPoint: { } point } curve) return;

        // Takes the focus just for this: the chart isn't a stop for the keyboard.
        IsTabStop = true;
        Focus(FocusState.Pointer);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(() =>
        {
            if (ReferenceEquals(curve.SelectedPoint, point)) curve.SelectedPoint = null;
        }));
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        UpdateCursor(e);
        if (Curve is not { } curve || _dragged is null || e.Pointer.PointerId != _dragPointerId) return;

        var position = e.GetCurrentPoint(_canvas).Position;
        curve.MovePoint(_dragged, TemperatureAt(position.X), PercentageAt(position.Y));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _dragPointerId) return;

        EndDrag();
        _canvas.ReleasePointerCaptures();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _dragged = null;
        _dragPointerId = null;
    }

    /// <summary>Asked of every move: a point redrawn elsewhere under a still pointer raises no exit.</summary>
    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    private void UpdateCursor(PointerRoutedEventArgs e)
    {
        // While dragging, the point dragged, wherever the pointer has got to.
        var over = _dragged ?? (e.OriginalSource as FrameworkElement)?.Tag;
        var cursor = over is CurvePointViewModel ? PointCursor : null;
        if (!ReferenceEquals(_cursor, cursor)) ProtectedCursor = _cursor = cursor;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Curve is not { } curve || e.OriginalSource is FrameworkElement { Tag: CurvePointViewModel }) return;

        var position = e.GetPosition(_canvas);
        if (position.X < 0 || position.X > PlotWidth || position.Y < PlotTop || position.Y > PlotTop + PlotHeight)
        {
            return;
        }

        curve.AddPointAt(TemperatureAt(position.X), PercentageAt(position.Y));
        e.Handled = true;
    }

    private static Color WithAlpha(Color color, double opacity) => DotMatrix.WithAlpha(color, opacity);

    private static readonly InputCursor PointCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);

    private Color ThemeColor(string key) => ThemeResources.Color(this, key);

    private Brush ThemeBrush(string key) => ThemeResources.Brush(this, key);
}
