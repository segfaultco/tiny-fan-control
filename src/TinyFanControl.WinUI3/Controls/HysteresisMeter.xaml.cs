using System;
using System.Text;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// A curve's hysteresis up close, in the chart's dot-matrix style. The middle column is the temperature the fan speed was
/// set at, and each column away from it is <see cref="HoldBand.StepC"/>: inside the band the speed is held, on the cool
/// side of it the fans slow down, on the warm side they speed up, so the cells step up from left to right. The column at
/// the current reading is picked out, as on the chart. Dragging changes the hysteresis.
/// </summary>
/// <remarks>
/// For the pointer only: the number box next to it is the same setting for the keyboard and for screen readers.
/// </remarks>
public sealed partial class HysteresisMeter : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve),
        typeof(CurveViewModel),
        typeof(HysteresisMeter),
        new PropertyMetadata(null));

    public static readonly DependencyProperty HoldProperty = DependencyProperty.Register(
        nameof(Hold),
        typeof(HoldBand),
        typeof(HysteresisMeter),
        new PropertyMetadata(null, (d, _) => ((HysteresisMeter)d).Redraw()));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit),
        typeof(string),
        typeof(HysteresisMeter),
        new PropertyMetadata("", (d, _) => ((HysteresisMeter)d).Redraw()));

    private const int Rows = 4;
    private const double Pitch = 8;
    private const double Cell = 6;

    /// <summary>Cells lit on the cool side, inside the band, and on the warm side.</summary>
    private const int CoolerRows = 1;
    private const int HeldRows = 2;
    private const int WarmerRows = 3;

    /// <summary>
    /// Less than the first has no room for the temperatures the band ends at, and less than the second none for the speeds
    /// beside them; more than the last only adds hysteresis nobody sets.
    /// </summary>
    private const double SmallestWidth = 118;
    private const double LabelledWidth = 176;
    private const double LargestWidth = 296;

    /// <summary>What the cells and grips were last drawn for.</summary>
    private (double Width, double HysteresisC, int Now) _drawn;
    private (bool IsOff, double LowC, double HighC, double CoolerPct, double WarmerPct, string Unit)? _drawnLabels;
    private readonly StringBuilder _off = new(256);
    private readonly StringBuilder _coolerCaps = new(128);
    private readonly StringBuilder _heldCells = new(128);
    private readonly StringBuilder _heldCaps = new(128);
    private readonly StringBuilder _warmerCells = new(128);
    private readonly StringBuilder _warmerCaps = new(128);
    private readonly StringBuilder _nowCells = new(64);
    private readonly StringBuilder _nowCaps = new(64);
    private uint? _dragPointerId;
    private bool _isOver;

    public HysteresisMeter()
    {
        InitializeComponent();
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Redraw());
    }

    /// <summary>The curve dragging changes.</summary>
    public CurveViewModel? Curve
    {
        get => (CurveViewModel?)GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    /// <summary>The curve's band, which is what it shows.</summary>
    public HoldBand? Hold
    {
        get => (HoldBand?)GetValue(HoldProperty);
        set => SetValue(HoldProperty, value);
    }

    /// <summary>The unit its temperatures are in, which changes them.</summary>
    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    /// <summary>The middle of the middle column. The strip is as wide as the control.</summary>
    private double Center => Math.Floor(ActualWidth / 2);

    /// <summary>Columns to each side of the middle one.</summary>
    private int Half => (int)((ActualWidth - Cell) / (2 * Pitch));

    /// <summary>The widest it can be in this much room with a column touching each end; 0 when that is too narrow for it.</summary>
    public static double FitWidth(double room)
    {
        var pairs = Math.Floor((Math.Min(room, LargestWidth) - Cell) / (2 * Pitch));
        var width = (pairs * 2 * Pitch) + Cell;
        return width >= SmallestWidth ? width : 0;
    }

    private void Redraw()
    {
        Root.Visibility = Hold is null ? Visibility.Collapsed : Visibility.Visible;
        if (Hold is not { } hold || !IsLoaded || Visibility == Visibility.Collapsed || ActualWidth <= 0) return;

        // Most readings change the labels at most.
        var now = Math.Clamp((int)Math.Round((hold.ReadingC - hold.CenterC) / HoldBand.StepC), -Half, Half);
        var drawn = (ActualWidth, hold.HysteresisC, now);
        if (drawn != _drawn)
        {
            _drawn = drawn;
            DrawCells(hold, now);
            DrawGrips(hold);
            CoolerSpeed.Visibility = WarmerSpeed.Visibility = ActualWidth >= LabelledWidth ? Visibility.Visible : Visibility.Collapsed;
        }

        var nextLabels = (hold.IsOff, hold.LowC, hold.HighC, hold.CoolerPercentage, hold.WarmerPercentage, Unit);
        if (nextLabels != _drawnLabels)
        {
            _drawnLabels = nextLabels;
            Labels.Opacity = hold.IsOff ? 0 : 1;
            CoolerLabel.Text = Format.PreciseTemperature(hold.LowC);
            CoolerSpeed.Text = Format.Percent(hold.CoolerPercentage);
            WarmerLabel.Text = Format.PreciseTemperature(hold.HighC);
            WarmerSpeed.Text = Format.Percent(hold.WarmerPercentage);
        }
    }

    private void DrawCells(HoldBand hold, int now)
    {
        _off.Clear();
        _coolerCaps.Clear();
        _heldCells.Clear();
        _heldCaps.Clear();
        _warmerCells.Clear();
        _warmerCaps.Clear();
        _nowCells.Clear();
        _nowCaps.Clear();

        for (var column = -Half; column <= Half; column++)
        {
            var offset = column * HoldBand.StepC;

            // One row lit on the cool side, so it is all cap.
            var (rows, cells, caps) = Math.Abs(offset) < hold.HysteresisC || column == 0 ? (HeldRows, _heldCells, _heldCaps)
                : offset < 0 ? (CoolerRows, _coolerCaps, _coolerCaps)
                : (WarmerRows, _warmerCells, _warmerCaps);
            if (column == now) (cells, caps) = (_nowCells, _nowCaps);

            for (var row = 0; row < Rows; row++)
            {
                var target = row >= rows ? _off : row == rows - 1 ? caps : cells;
                DotMatrix.AddCell(target, Center + (column * Pitch) - (Cell / 2), 1 + ((Rows - 1 - row) * Pitch), Cell);
            }
        }

        OffCells.Data = DotMatrix.Parse(_off);
        CoolerCaps.Data = DotMatrix.Parse(_coolerCaps);
        HeldCells.Data = DotMatrix.Parse(_heldCells);
        HeldCaps.Data = DotMatrix.Parse(_heldCaps);
        WarmerCells.Data = DotMatrix.Parse(_warmerCells);
        WarmerCaps.Data = DotMatrix.Parse(_warmerCaps);
        NowCells.Data = DotMatrix.Parse(_nowCells);
        NowCaps.Data = DotMatrix.Parse(_nowCaps);
    }

    private void DrawGrips(HoldBand hold)
    {
        // At the first column past the band, or the strip's end when the band is wider than it shows. With no band, either
        // side of the middle column.
        var reach = Math.Max(Math.Min(hold.HysteresisC / HoldBand.StepC * Pitch, (Half * Pitch) + (Cell / 2) - (CoolerGrip.Width / 2)), Pitch * 0.75);
        Canvas.SetLeft(CoolerGrip, Center - reach - (CoolerGrip.Width / 2));
        Canvas.SetLeft(WarmerGrip, Center + reach - (WarmerGrip.Width / 2));
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(Strip);
        if (pointer.PointerDeviceType == PointerDeviceType.Mouse && !pointer.Properties.IsLeftButtonPressed) return;

        _dragPointerId = e.Pointer.PointerId;
        Strip.CapturePointer(e.Pointer);
        Drag(pointer.Position.X);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _dragPointerId) return;

        Drag(e.GetCurrentPoint(Strip).Position.X);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _dragPointerId) return;

        // Releasing the capture raises PointerCaptureLost, which ends the drag's look.
        _dragPointerId = null;
        Strip.ReleasePointerCaptures();
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _dragPointerId = null;
        UpdateState();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isOver = true;
        UpdateState();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isOver = false;
        UpdateState();
    }

    private void UpdateState() =>
        VisualStateManager.GoToState(this, _isOver || _dragPointerId is not null ? "PointerOver" : "Normal", false);

    private void Drag(double x) => Curve?.DragHysteresis(Math.Min(Math.Abs(x - Center) / Pitch, Half) * HoldBand.StepC);
}
