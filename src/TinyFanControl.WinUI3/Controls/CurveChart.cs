using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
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

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// Interactive plot of a drafted fan curve, drawn as a dot matrix: each column of square cells is a slice of
/// temperature, lit up to the fan speed the curve gives there. Drag a handle to move a point, double-click empty
/// space to add one. The column at the sensor's current temperature is highlighted; around it, the columns the hysteresis
/// holds the fan speed over are flattened to that speed, quietly: the hysteresis is set beside its number box, not here.
/// A fan that runs the curve as a firmware table has that table overlaid on it, and a boost curve marks the most its fans
/// add; a level fan gets nothing extra. Where the curve leaves a fan nearly stopped while it is hot, the columns are red up to
/// the speed that wouldn't be. Disabling the control fades it and ignores input.
/// </summary>
/// <remarks>
/// The matrix can hold thousands of cells, so it is painted into one bitmap at the screen's pixel density
/// instead of being built from shapes. Cells and gaps are whole device pixels, which keeps cells crisp. The matrix spans
/// the control from edge to edge: the pixels that whole cells would leave over go one each to some of the columns.
/// </remarks>
public sealed partial class CurveChart : UserControl
{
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

    // What was last drawn, so that a redraw only draws what looks different now.
    private ChartFrame? _frame;
    private MatrixContent? _drawnMatrix;
    private Palette _palette;
    private int? _drawnStaticLayer;
    private (double Temperature, TemperatureUnit Unit, double Percentage, int Column, double? LowC, double? HighC, bool OverRed)? _drawnLabel;
    private bool _dirtyWhileHidden;

    private readonly DispatcherQueueHandler _queuedRedraw;
    private bool _redrawQueued;

    /// <summary>The point being dragged.</summary>
    private CurvePointViewModel? _dragged;
    private uint? _dragPointerId;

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
            XamlRoot?.Changed += OnXamlRootChanged;
            Motion.ActivityChanged += OnActivityChanged;
            Subscribe(Curve);
            Redraw();
        };
        Unloaded += (_, _) =>
        {
            XamlRoot?.Changed -= OnXamlRootChanged;
            Motion.ActivityChanged -= OnActivityChanged;
            Unsubscribe(Curve);
        };
    }

    private void OnActivityChanged()
    {
        if (_dirtyWhileHidden) Redraw();
    }

    /// <remarks>Kept as a CLR property so <c>{x:Bind}</c> stays in C# instead of crossing the WinRT ABI.</remarks>
    public CurveViewModel? Curve
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            var oldCurve = field;
            field = value;
            OnCurveSet(oldCurve);
        }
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
    }

    private void Unsubscribe(CurveViewModel? curve) => curve?.CurveChanged -= OnCurveChanged;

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
        if (Curve is not { } curve || _columns < 4 || _rows < 4)
        {
            if (_frame is null) return;

            _frame = null;
            _drawnMatrix = null;
            _drawnHold = null;
            _staticLayer.Children.Clear();
            _matrix.Visibility = Visibility.Collapsed;
            _operatingLabel.Visibility = Visibility.Collapsed;
            return;
        }

        var frame = new ChartFrame(_scale, _widthPx, _rows, PlotTop, ActualTheme);
        if (frame != _frame)
        {
            LayOutMatrix();
            _frame = frame;
            _drawnMatrix = null;
            _drawnStaticLayer = null;
            _drawnLabel = null;
        }

        var operating = curve.OperatingPoint;
        var hold = curve.Hold is { IsOff: false } band ? band : null;

        DrawMatrix(ContentOf(curve, operating, hold));
        DrawStep(curve, hold);

        var staticLayer = HashStaticLayer(curve);
        if (staticLayer != _drawnStaticLayer)
        {
            _drawnStaticLayer = staticLayer;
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
            _drawnLabel = null;
        }

        _drawnHold = hold is null ? null : (curve.Id, hold);

        if (curve.TakeReveal() && Motion.IsEnabled)
        {
            // Once the page is laid out: a new height for the chart draws the points again, and those would miss it.
            LayoutUpdated += OnRevealLaidOut;
        }
    }

    private void OnRevealLaidOut(object? sender, object e)
    {
        LayoutUpdated -= OnRevealLaidOut;
        PlayReveal();
    }

    /// <summary>
    /// Everything the static layer is drawn from, apart from the frame. A handle holds on to its point, so a new point needs a
    /// new handle even where the old one was.
    /// </summary>
    private static int HashStaticLayer(CurveViewModel curve)
    {
        var hash = new HashCode();
        for (var i = 0; i < curve.Points.Count; i++)
        {
            var point = curve.Points[i];
            hash.Add(RuntimeHelpers.GetHashCode(point));
            hash.Add(point.TemperatureC);
            hash.Add(point.Percentage);
        }

        hash.Add(RuntimeHelpers.GetHashCode(curve.SelectedPoint));

        if (curve.Overlay is { } overlay)
        {
            for (var i = 0; i < overlay.Points.Count; i++) hash.Add(overlay.Points[i]);
        }

        for (var i = 0; i < curve.BoostLimits.Count; i++) hash.Add(curve.BoostLimits[i]);

        hash.Add(Temperatures.Unit);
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
            if (child is not CurvePointHandle handle) continue;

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
            if (child is not CurvePointHandle handle) continue;

            var position = Math.Clamp((Canvas.GetLeft(handle) + (handle.Width / 2)) / _matrix.Width, 0, 1);
            handle.Opacity = swept >= position ? 1 : 0;
        }
    }
#endif

    private MatrixContent ContentOf(CurveViewModel curve, (double TemperatureC, double Percentage)? operating, HoldBand? hold)
    {
        // The same array for the same points: a copy would be garbage on every reading.
        var points = _drawnMatrix is { } last && IsShapeOf(curve, last.Points) ? last.Points : curve.DraftPoints();
        var (nowColumn, nowLit) = operating is { } now ? (ColumnAt(now.TemperatureC), LitRows(now.Percentage)) : (-1, 0);
        var slow = curve.SlowWhenHotCurve;
        if (hold is null) return new MatrixContent(points, slow, nowColumn, nowLit, 0, 0, 0);

        // The columns with their middle strictly inside the band.
        var heldFrom = (int)Math.Floor((hold.LowC * _columns / CurveMath.MaxTemperatureC) - 0.5) + 1;
        var heldTo = (int)Math.Ceiling((hold.HighC * _columns / CurveMath.MaxTemperatureC) - 0.5);
        return new MatrixContent(points, slow, nowColumn, nowLit, heldFrom, heldTo, LitRows(hold.Percentage));
    }

    private static bool IsShapeOf(CurveViewModel curve, CurvePoint[] points)
    {
        if (points.Length != curve.Points.Count) return false;
        for (var i = 0; i < points.Length; i++)
        {
            if (points[i].TemperatureC != curve.Points[i].TemperatureC || points[i].Percentage != curve.Points[i].Percentage) return false;
        }

        return true;
    }

    private void LayOutMatrix()
    {
        var stridePx = (_widthPx + BitmapStepPx - 1) / BitmapStepPx * BitmapStepPx;
        var heightPx = (_rows * _pitchPx) - _gapPx;
        if (_bitmap is null || _bitmap.PixelWidth != stridePx || _bitmap.PixelHeight != heightPx)
        {
            _matrix.Source = _bitmap = new WriteableBitmap(stridePx, heightPx);
        }

        _matrix.Width = stridePx / _scale;
        _matrix.Height = heightPx / _scale;
        Canvas.SetTop(_matrix, PlotTop);
        _matrix.Visibility = Visibility.Visible;
    }

    /// <summary>Paints the columns that look different from how they were last painted.</summary>
    private unsafe void DrawMatrix(MatrixContent matrix)
    {
        if (matrix == _drawnMatrix) return;

        // Painted in place: a copy to paint into would double the megabytes this bitmap takes.
        var bitmap = _bitmap!;
        if (!WindowsRuntimeMarshal.TryGetDataUnsafe(bitmap.PixelBuffer, out var data)) return;
        var stridePx = bitmap.PixelWidth;
        var pixels = new Span<uint>((void*)data, stridePx * bitmap.PixelHeight);

        // Gaps, trimmed corners and what is right of the matrix are never painted, so cells that moved would stay.
        if (_bitmapLayout != (_widthPx, _pitchPx))
        {
            pixels.Clear();
            _bitmapLayout = (_widthPx, _pitchPx);
        }

        // Windows can change a color, such as the accent, without changing the theme: don't mix the old one with the new.
        var palette = ReadPalette();
        var last = palette == _palette ? _drawnMatrix : null;
        _palette = palette;

        for (var i = 0; i < _columns; i++)
        {
            // Most columns show the same curve as before, and nothing else.
            if (matrix.Points == last?.Points && matrix.Slow == last?.Slow && matrix.LookOf(i) == Look.Plain && last?.LookOf(i) == Look.Plain) continue;

            var column = ColumnOf(matrix, i);
            if (last is { } before && column == ColumnOf(before, i)) continue;
            PaintColumn(pixels, stridePx, i, column);
        }

        bitmap.Invalidate();
        _drawnMatrix = matrix;
    }

    private Column ColumnOf(in MatrixContent matrix, int index)
    {
        var look = matrix.LookOf(index);
        var slow = matrix.Slow is { } curve &&
            CurveMath.IsSlowWhenHot(curve, (double)index / _columns * CurveMath.MaxTemperatureC, (index + 1.0) / _columns * CurveMath.MaxTemperatureC);
        if (look == Look.Now) return new Column(look, matrix.NowLit, 0, slow);

        // Each column shows the curve at the temperature in its middle.
        var onCurve = LitRows(CurveMath.Evaluate(matrix.Points, (index + 0.5) / _columns * CurveMath.MaxTemperatureC));
        return look == Look.Held ? new Column(look, matrix.HeldLit, onCurve, slow) : new Column(look, onCurve, 0, slow);
    }

    private Palette ReadPalette()
    {
        var accent = ThemeColor("AccentFillColorDefaultBrush");
        var caution = ThemeColor("SystemFillColorCautionBrush");
        var critical = ThemeColor("SystemFillColorCriticalBrush");
        var idle = ThemeColor("DividerStrokeColorDefaultBrush");
        var off = Premultiply(idle);

        // Held columns keep the curve's color a shade quieter, so the band reads as part of the curve, not laid over it.
        // Where holding differs from the curve, the cells take a faint cast of the side it errs to.
        return new Palette(
            Plain: (Premultiply(accent), Premultiply(WithAlpha(accent, 0.55)), off),
            Now: (Premultiply(caution), Premultiply(WithAlpha(caution, 0.55)), Premultiply(WithAlpha(idle, 2))),
            Held: (Premultiply(WithAlpha(accent, 0.8)), Premultiply(WithAlpha(accent, 0.4)), off),
            Withheld: Premultiply(WithAlpha(ThemeColor(WarmerBrushKey), 0.3)),
            Kept: Premultiply(WithAlpha(ThemeColor(CoolerBrushKey), 0.5)),
            Slow: (Premultiply(critical), Premultiply(WithAlpha(critical, 0.65))));
    }

    private void PaintColumn(Span<uint> pixels, int stridePx, int index, Column column)
    {
        var (cap, body, off) = column.Look switch
        {
            Look.Now => _palette.Now,
            Look.Held => _palette.Held,
            _ => _palette.Plain,
        };
        var left = ColumnLeftPx(index);
        var width = ColumnLeftPx(index + 1) - _gapPx - left;
        var slowRows = column.Slow ? SlowRows : 0;

        for (var row = 0; row < _rows; row++)
        {
            // Row 0 is the bottom of the chart.
            var color = row >= column.Lit ? off : row == column.Lit - 1 ? cap : body;

            // What holding costs or saves: speed the curve asks for and doesn't get, or gets and doesn't ask for.
            if (column.Look == Look.Held)
            {
                if (row >= column.Lit && row < column.OnCurve) color = _palette.Withheld;
                else if (row < column.Lit && row >= column.OnCurve) color = _palette.Kept;
            }

            // The current reading keeps its color; the red above it still says that it is slow.
            if (row < slowRows && (row >= column.Lit || column.Look != Look.Now)) color = row < column.Lit ? _palette.Slow.Lit : _palette.Slow.Off;

            FillCell(pixels, stridePx, left, width, _rows - 1 - row, color);
        }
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

    /// <summary>How many cells of a slow column are red. Rounded up, so that there is always one, also where the curve lights none.</summary>
    private int SlowRows => (int)Math.Ceiling(CurveMath.SlowPercentage / 100 * _rows);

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
        AddLabel(Strings.BoostOverAuto, 0, 0, PlotWidth, TextAlignment.Left, labelBrush);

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
        if (hold is null || curve.IsDirty || DebugSnapshot.IsRequested) return;
        if (_drawnHold is not { } drawn || drawn.CurveId != curve.Id || drawn.Hold.HysteresisC != hold.HysteresisC) return;

        var change = Math.Round(hold.Percentage) - Math.Round(drawn.Hold.Percentage);
        if (change == 0 || drawn.Hold.CenterC == hold.CenterC || !Motion.IsEnabled) return;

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
        var overRed = temperatureC >= CurveMath.HotTemperatureC && Curve is { IsSlowWhenHot: true };

        // Rounded as the text rounds, or a reading that reaches a half would keep the label from before it.
        var label = (
            Math.Round(Temperatures.ToShown(temperatureC), MidpointRounding.AwayFromZero),
            Temperatures.Unit,
            Math.Round(percentage, MidpointRounding.AwayFromZero),
            column,
            hold?.LowC,
            hold?.HighC,
            overRed);
        if (label == _drawnLabel) return;
        _drawnLabel = label;

        var columnLeft = ColumnLeftPx(column) / _scale;
        var columnRight = ColumnLeftPx(column + 1) / _scale;
        var top = Y(percentage);

        // On the red cells it couldn't be read.
        if (overRed) top = Math.Min(top, Y(100.0 * SlowRows / _rows));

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

        _operatingLabel.Text = Strings.OperatingPoint.With(Format.Temperature(temperatureC), percentage);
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
            var handle = new CurvePointHandle(point, PointCursor)
            {
                Width = HandleHitSize,
                Height = HandleHitSize,
                Background = _transparent,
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
        if (sender is not CurvePointHandle { Point: var point } || Curve is not { } curve) return;

        var pointer = e.GetCurrentPoint(_canvas);
        if (pointer.PointerDeviceType == PointerDeviceType.Mouse && !pointer.Properties.IsLeftButtonPressed) return;

        _dragged = point;
        _dragPointerId = e.Pointer.PointerId;
        ProtectedCursor = PointCursor;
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
        ProtectedCursor = null;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Curve is not { } curve || e.OriginalSource is CurvePointHandle) return;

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

    /// <summary>What all of the chart is drawn for: when it changes, all of it is drawn again.</summary>
    private readonly record struct ChartFrame(double Scale, int WidthPx, int Rows, double PlotTop, ElementTheme Theme);

    /// <summary>What the matrix shows: the curve, the current reading, and the band that the hysteresis holds.</summary>
    /// <param name="Slow">The curve whose slow part, while it is hot, is marked; null for none.</param>
    /// <param name="NowColumn">-1 without a reading.</param>
    /// <param name="HeldTo">The column after the last one held.</param>
    private readonly record struct MatrixContent(CurvePoint[] Points, IReadOnlyList<CurvePoint>? Slow, int NowColumn, int NowLit, int HeldFrom, int HeldTo, int HeldLit)
    {
        public Look LookOf(int column) =>
            column == NowColumn ? Look.Now : column >= HeldFrom && column < HeldTo ? Look.Held : Look.Plain;
    }

    /// <summary>How one column of the matrix looks.</summary>
    /// <param name="Lit">How many of its cells are lit, from the bottom.</param>
    /// <param name="OnCurve">How many the curve would light, for a held one.</param>
    /// <param name="Slow">Whether a fan nearly stops somewhere in it, while it is hot.</param>
    private readonly record struct Column(Look Look, int Lit, int OnCurve, bool Slow);

    private enum Look
    {
        Plain,

        /// <summary>The hysteresis holds the speed over it.</summary>
        Held,

        /// <summary>At the current reading.</summary>
        Now,
    }

    /// <summary>The theme's colors as pixels: a column's top lit cell, the lit ones under it, and the unlit ones.</summary>
    private readonly record struct Palette(
        (uint Cap, uint Body, uint Off) Plain,
        (uint Cap, uint Body, uint Off) Now,
        (uint Cap, uint Body, uint Off) Held,
        uint Withheld,
        uint Kept,
        (uint Lit, uint Off) Slow);
}

/// <summary>A draggable point handle that sets its own hover cursor through <see cref="UIElement.ProtectedCursor"/>.</summary>
internal sealed partial class CurvePointHandle : Grid
{
    public CurvePointHandle(CurvePointViewModel point, InputCursor cursor)
    {
        Point = point;
        ProtectedCursor = cursor;
    }

    public CurvePointViewModel Point { get; }
}
