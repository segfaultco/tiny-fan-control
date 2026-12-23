using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>Small outline picture of a fan, processor, graphics card or other sensor source.</summary>
public sealed partial class DeviceIcon : UserControl
{
    private DeviceIconKind _kind = DeviceIconKind.Fan;
    private double _spinRpm;

    private Path? _blades;
    private FanSpin? _spin;

    public DeviceIcon()
    {
        InitializeComponent();
        ShowKind();
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) =>
        {
            if (_blades is not null) _blades.Stroke = Foreground;
        });
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateSpin());
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Motion.ActivityChanged += UpdateSpin;
        UpdateSpin();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Motion.ActivityChanged -= UpdateSpin;
        StopSpin();
    }

    public DeviceIconKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            ShowKind();
        }
    }

    /// <summary>A fan's measured speed. Above zero, a fan icon's blades turn, faster for a faster fan.</summary>
    public double SpinRpm
    {
        get => _spinRpm;
        set
        {
            if (_spinRpm == value) return;
            _spinRpm = value;
            UpdateSpin();
        }
    }

    // A geometry can belong to one Path only, so each icon parses its own copy.
    private static Geometry Parse(string data) => DotMatrix.Parse(data);

    private void ShowKind()
    {
        StopSpin();
        Glyph.Data = Parse(PathData(Kind));
        UpdateSpin();
    }

    /// <summary>Starts, retimes or stops the blades. Honors "Animation effects", window visibility, and collapsed state.</summary>
    private void UpdateSpin()
    {
        var spin = Kind == DeviceIconKind.Fan && SpinRpm > 0 && IsLoaded && Motion.IsEnabled && Motion.IsWindowShown && Motion.IsEffectivelyVisible(this);
        if (!spin)
        {
            StopSpin();
            return;
        }

        _spin ??= DrawBlades();
        _spin.Turn(SpinRpm);
    }

    private FanSpin DrawBlades()
    {
        // The housing stays still; the blades and hub turn about the icon's center.
        Glyph.Data = Parse(FanHousing);
        _blades = new Path
        {
            Width = 16,
            Height = 16,
            Data = Parse(FanBlades),
            Stroke = Foreground,
            StrokeThickness = Glyph.StrokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        Surface.Children.Add(_blades);
        return new FanSpin(new Vector3(8, 8, 0), 0, _blades);
    }

    private void StopSpin()
    {
        if (_blades is null) return;

        _spin?.Stop();
        _spin = null;
        Surface.Children.Remove(_blades);
        _blades = null;
        if (Kind == DeviceIconKind.Fan) Glyph.Data = Parse(PathData(Kind));
    }

    private static string PathData(DeviceIconKind kind) => kind switch
    {
        // Processor: a die with pins on every side.
        DeviceIconKind.Cpu =>
            "M5,3.5 H11 A1.5,1.5 0 0 1 12.5,5 V11 A1.5,1.5 0 0 1 11,12.5 H5 A1.5,1.5 0 0 1 3.5,11 V5 A1.5,1.5 0 0 1 5,3.5 Z " +
            "M6.5,6.5 H9.5 V9.5 H6.5 Z " +
            "M6,1.5 V3.5 M10,1.5 V3.5 M6,12.5 V14.5 M10,12.5 V14.5 M1.5,6 H3.5 M1.5,10 H3.5 M12.5,6 H14.5 M12.5,10 H14.5",

        // Graphics card: a board with a cooler fan and an edge connector.
        DeviceIconKind.Gpu =>
            "M1.5,3.5 H13 A1.5,1.5 0 0 1 14.5,5 V10.5 A1.5,1.5 0 0 1 13,12 H1.5 Z " +
            "M4,12 V14 H10 V12 " +
            "M4.125,7.75 A1.875,1.875 0 1 1 7.875,7.75 A1.875,1.875 0 1 1 4.125,7.75 Z " +
            "M10.5,6.25 H12 M10.5,8.5 H12",

        // Any other temperature reading.
        DeviceIconKind.Thermometer =>
            "M6.5,9.6 V3.5 A1.5,1.5 0 0 1 9.5,3.5 V9.6 A3,3 0 1 1 6.5,9.6 Z M8,6.5 V11.5",

        // Storage drive.
        DeviceIconKind.Drive =>
            "M3,2.5 H13 A1,1 0 0 1 14,3.5 V12.5 A1,1 0 0 1 13,13.5 H3 A1,1 0 0 1 2,12.5 V3.5 A1,1 0 0 1 3,2.5 Z " +
            "M2,10 H14 M11.5,11.75 H11.6",

        // Memory module.
        DeviceIconKind.Memory =>
            "M1.5,4.5 H14.5 V10.5 H1.5 Z " +
            "M4,6.75 V8.25 M7,6.75 V8.25 M10,6.75 V8.25 M3,10.5 V12.5 M6,10.5 V12.5 M10,10.5 V12.5 M13,10.5 V12.5",

        // Case fan: square housing, three blades round a hub.
        _ => FanHousing + " " + FanBlades,
    };

    private const string FanHousing =
        "M3.5,1.5 H12.5 A2,2 0 0 1 14.5,3.5 V12.5 A2,2 0 0 1 12.5,14.5 H3.5 A2,2 0 0 1 1.5,12.5 V3.5 A2,2 0 0 1 3.5,1.5 Z";

    /// <summary>Blades and hub, centered on (8, 8) so they can turn in place.</summary>
    private const string FanBlades =
        "M8,6.6 C7.6,5 8.2,3.6 9.6,3.7 C10.9,3.8 11.1,5.4 9.4,7.2 " +
        "M9.21,8.7 C10.8,9.15 11.71,10.37 10.92,11.54 C10.19,12.61 8.7,11.98 7.99,9.61 " +
        "M6.79,8.7 C5.6,9.85 4.09,10.03 3.48,8.76 C2.91,7.59 4.2,6.62 6.61,7.19 " +
        "M7.3,8 A0.7,0.7 0 1 1 8.7,8 A0.7,0.7 0 1 1 7.3,8 Z";
}
