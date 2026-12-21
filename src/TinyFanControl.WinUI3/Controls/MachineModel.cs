using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using Windows.Foundation;
using Windows.UI;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>A fan as the model draws it: where it sits, which of that place's slots it fills, and how fast it turns.</summary>
public sealed record ModelFan(string Id, FanPosition Position, int Slot, double Rpm, bool IsSelected);

/// <summary>
/// The user's machine drawn in the app icon's isometric style: a tower or a small case with a glass side panel, a
/// mini PC, an open laptop or a handheld. Placed fans sit where the user put them and turn at their live speed. While a fan is
/// being placed, each place with room for it shows an open slot that can be clicked.
/// </summary>
/// <remarks>
/// Drawn in millimetres with a fixed isometric projection and scaled to fit by a Viewbox. Flat parts (a fan, the
/// keyboard, the front mesh) are drawn in their own 2D space and mapped onto their face with one affine matrix, the
/// same way the icon's SVG maps its fan. Parts are painted back to front in an authored order, not sorted.
/// The view looks at the front and the left side: x runs right to left across the machine, y from back to front, z up.
/// </remarks>
public sealed partial class MachineModel : UserControl
{
    private MachineKind _kind = MachineKind.Tower;
    private bool _isCompact;
    private IReadOnlyList<ModelFan>? _fans;
    private IReadOnlyList<FanPosition>? _openPositions;

    private const double Cos30 = 0.86602540378;
    private const double Rise = 0.32;
    private const string RotationProperty = "RotationAngleInDegrees";
    private const double TurnsPerSecondPerRpm = 1 / 1500d;

    // The icon's fan, in its own units: a 100 × 100 frame round a 43-radius throat.
    private const double FanUnits = 100;

    private const string BladeData =
        "M10.76 -2.29L12.38 -2.53L14.03 -2.64L15.7 -2.64L17.37 -2.53L19.06 -2.31L20.74 -1.96L22.42 -1.49L24.09 -0.89L25.75 -0.15L27.38 0.71L28.98 1.72L30.53 2.87L32.04 4.16L33.48 5.59L34.85 7.17L36.15 8.89L37.35 10.74L38.44 12.74A40.5 40.5 0 0 1 22.56 33.64L23.33 31.08L23.88 28.56L24.2 26.09L24.32 23.68L24.24 21.36L23.97 19.13L23.52 17.01L22.92 15L22.17 13.11L21.28 11.34L20.26 9.72L19.14 8.22L17.92 6.87L16.62 5.67L15.24 4.6L13.8 3.68L12.3 2.9L10.76 2.29Z" +
        "M8.5 6.98L9.7 8.1L10.81 9.32L11.85 10.62L12.81 12L13.68 13.46L14.46 14.99L15.14 16.6L15.72 18.28L16.18 20.04L16.51 21.85L16.72 23.73L16.79 25.66L16.72 27.64L16.5 29.66L16.13 31.72L15.59 33.8L14.89 35.9L14.01 38A40.5 40.5 0 0 1 -12.23 38.61L-9.75 37.62L-7.44 36.47L-5.3 35.19L-3.35 33.78L-1.59 32.27L-0.02 30.67L1.37 29L2.57 27.27L3.57 25.5L4.4 23.71L5.04 21.9L5.5 20.09L5.8 18.3L5.93 16.52L5.9 14.78L5.72 13.08L5.4 11.43L4.91 9.84Z" +
        "M-0.16 11L-0.29 12.64L-0.55 14.27L-0.92 15.89L-1.4 17.5L-1.99 19.09L-2.71 20.66L-3.54 22.19L-4.5 23.69L-5.58 25.14L-6.79 26.53L-8.13 27.87L-9.59 29.13L-11.18 30.31L-12.9 31.4L-14.74 32.38L-16.71 33.26L-18.78 34.02L-20.98 34.65A40.5 40.5 0 0 1 -37.81 14.51L-35.49 15.83L-33.15 16.92L-30.82 17.79L-28.5 18.44L-26.22 18.87L-23.99 19.11L-21.82 19.15L-19.72 19.01L-17.71 18.69L-15.79 18.22L-13.98 17.59L-12.28 16.83L-10.69 15.94L-9.22 14.94L-7.88 13.83L-6.66 12.63L-5.57 11.35L-4.63 9.98Z" +
        "M-8.7 6.73L-10.06 7.65L-11.5 8.47L-13 9.19L-14.55 9.82L-16.17 10.34L-17.84 10.76L-19.56 11.07L-21.32 11.25L-23.13 11.31L-24.98 11.24L-26.85 11.02L-28.75 10.66L-30.67 10.15L-32.59 9.49L-34.51 8.66L-36.42 7.68L-38.31 6.52L-40.16 5.2A40.5 40.5 0 0 1 -34.92 -20.52L-34.51 -17.88L-33.9 -15.37L-33.12 -13L-32.19 -10.79L-31.1 -8.73L-29.89 -6.84L-28.57 -5.12L-27.16 -3.57L-25.66 -2.19L-24.09 -0.99L-22.47 0.04L-20.81 0.89L-19.13 1.58L-17.43 2.1L-15.72 2.47L-14.03 2.67L-12.34 2.72L-10.69 2.6Z" +
        "M-10.69 -2.6L-12.25 -3.09L-13.79 -3.71L-15.29 -4.43L-16.75 -5.26L-18.17 -6.19L-19.54 -7.23L-20.85 -8.39L-22.09 -9.65L-23.27 -11.03L-24.36 -12.52L-25.36 -14.12L-26.26 -15.83L-27.06 -17.65L-27.74 -19.57L-28.29 -21.58L-28.71 -23.69L-28.99 -25.88L-29.11 -28.16A40.5 40.5 0 0 1 -5.73 -40.09L-7.54 -38.12L-9.12 -36.09L-10.49 -34L-11.63 -31.89L-12.57 -29.76L-13.29 -27.64L-13.81 -25.53L-14.14 -23.46L-14.28 -21.43L-14.25 -19.45L-14.04 -17.55L-13.68 -15.72L-13.16 -13.97L-12.51 -12.31L-11.73 -10.76L-10.83 -9.3L-9.82 -7.95L-8.7 -6.73Z" +
        "M-4.63 -9.98L-5.22 -11.51L-5.7 -13.09L-6.07 -14.71L-6.33 -16.37L-6.49 -18.06L-6.53 -19.79L-6.44 -21.53L-6.23 -23.29L-5.88 -25.07L-5.4 -26.85L-4.77 -28.63L-4 -30.41L-3.07 -32.16L-2 -33.89L-0.77 -35.58L0.62 -37.22L2.16 -38.8L3.87 -40.32A40.5 40.5 0 0 1 27.77 -29.48L25.11 -29.66L22.53 -29.63L20.05 -29.4L17.68 -28.98L15.43 -28.38L13.32 -27.62L11.35 -26.72L9.52 -25.68L7.85 -24.53L6.33 -23.27L4.96 -21.92L3.76 -20.49L2.71 -19L1.83 -17.46L1.1 -15.88L0.52 -14.27L0.09 -12.64L-0.16 -11Z" +
        "M4.91 -9.84L5.74 -11.26L6.68 -12.62L7.72 -13.92L8.85 -15.16L10.08 -16.34L11.4 -17.44L12.82 -18.46L14.33 -19.39L15.93 -20.23L17.63 -20.96L19.41 -21.58L21.28 -22.08L23.23 -22.45L25.25 -22.69L27.34 -22.78L29.48 -22.72L31.69 -22.5L33.93 -22.11A40.5 40.5 0 0 1 40.36 3.33L38.84 1.13L37.21 -0.86L35.48 -2.66L33.68 -4.25L31.81 -5.63L29.9 -6.81L27.96 -7.79L26.01 -8.57L24.07 -9.16L22.13 -9.56L20.23 -9.79L18.36 -9.84L16.55 -9.73L14.79 -9.46L13.1 -9.04L11.48 -8.49L9.94 -7.81L8.5 -6.98Z";

    /// <summary>
    /// A desktop case, in mm: its size, the rim round its glass, how round its upright edges are, how far its mesh is
    /// held in from them, and the size of its feet.
    /// </summary>
    private sealed record DesktopCase(double Width, double Depth, double Height, double Rim, double Round, double Margin, double Foot)
    {
        public double Top => Feet + Height;
    }

    // Deep and tall enough that its front and top, which hide what is close behind them, leave the fans inside in view.
    private static readonly DesktopCase Tower = new(240, 560, 560, 16, 20, 24, 52);

    // Narrow for the same reason: its one fan on the floor sits near the front.
    private static readonly DesktopCase SmallCase = new(170, 360, 290, 11, 13, 17, 36);

    private const double Feet = 14;

    /// <summary>How far a fan on the outside of a case stands out of its mesh; the rest of it is sunk in.</summary>
    private const double OuterLift = 7;

    // Mini PC: a square box, as wide as it is deep, on a foot set in from its edges.
    private const double MiniWidth = 130;
    private const double MiniHeight = 52;
    private const double MiniRound = 24;
    private const double MiniFoot = 6;
    private const double MiniTop = MiniFoot + MiniHeight;

    // Laptop base and lid.
    private const double LaptopWidth = 330;
    private const double LaptopDepth = 230;
    private const double LaptopBase = 16;
    private const double LidLength = 215;
    private const double LidTiltDegrees = 14;

    /// <summary>
    /// The radius of the opening in a laptop's deck or a mini PC's lid over a fan, for each mm of the fan's size: its
    /// throat, and a little of the frame round it.
    /// </summary>
    private const double Opening = 0.47;

    // Handheld body, lying flat with its top edge away from the viewer.
    private const double HandheldDepth = 118;
    private const double HandheldWidth = 290;
    private const double HandheldThickness = 20;

    private readonly Viewbox _viewbox = new() { Stretch = Stretch.Uniform };
    private readonly Canvas _host = new();
    private readonly Dictionary<string, SpinEntry> _spinning = new(StringComparer.Ordinal);

    private Palette _palette = Palette.Aluminium;
    private Canvas _scene = new();
    private ModelFan[] _drawnFans = [];
    private bool _hasDrawn;
    private HashSet<string> _shownFans = new(StringComparer.Ordinal);
    private double _minX, _minY, _maxX, _maxY;

    private sealed class SpinEntry(Path[] parts, double rpm)
    {
        public Path[] Parts { get; } = parts;
        public double Rpm { get; set; } = rpm;
        public AnimationController? Controller { get; set; }
        public float PlaybackRate { get; set; } = -1f;
    }

    public MachineModel()
    {
        IsTabStop = false;
        _viewbox.Child = _host;
        Content = _viewbox;

        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateSpins());
        ActualThemeChanged += (_, _) => Rebuild();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Motion.ActivityChanged += UpdateSpins;
        Rebuild();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Motion.ActivityChanged -= UpdateSpins;
        StopSpins();
    }

    private bool CanSpin => IsLoaded && Motion.IsEnabled && Motion.IsWindowShown && Motion.IsEffectivelyVisible(this);

    /// <summary>Raised when an open slot is clicked, with the place it stands for.</summary>
    public event EventHandler<FanPlace>? SlotClicked;

    /// <summary>Raised when the pointer moves onto an open slot, with its place, and with None when it leaves.</summary>
    public event EventHandler<FanPosition>? SlotHovered;

    /// <summary>Raised when a placed fan is clicked, with its id.</summary>
    public event EventHandler<string>? FanClicked;

    public MachineKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            OnKindChanged();
        }
    }

    /// <remarks>Kept as a CLR property so <c>{x:Bind}</c> does not marshal managed arrays across the WinRT ABI.</remarks>
    public IReadOnlyList<ModelFan>? Fans
    {
        get => _fans;
        set
        {
            if (ReferenceEquals(_fans, value)) return;
            _fans = value;
            OnFansChanged();
        }
    }

    /// <summary>Where to offer the slots no fan is in, for the fan being placed. Empty or null shows none.</summary>
    /// <remarks>Kept as a CLR property so <c>{x:Bind}</c> does not marshal enum arrays across the WinRT ABI.</remarks>
    public IReadOnlyList<FanPosition>? OpenPositions
    {
        get => _openPositions;
        set
        {
            if (ReferenceEquals(_openPositions, value)) return;
            _openPositions = value;
            Rebuild();
        }
    }

    /// <summary>Drops the fine detail (mesh, keys, the inside of the case) for small pictures.</summary>
    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            if (_isCompact == value) return;
            _isCompact = value;
            Rebuild();
        }
    }

    private void OnKindChanged()
    {
        Rebuild();
        RiseIn();
    }

    /// <summary>New readings only retime the blades; a fan moving, appearing or getting picked redraws the model.</summary>
    private void OnFansChanged()
    {
        var fans = Fans;
        if (_hasDrawn && _host.Children.Count > 0 && SameStructure(fans, _drawnFans))
        {
            if (fans is not null)
            {
                for (var i = 0; i < fans.Count; i++) Retime(fans[i]);
            }

            return;
        }

        Rebuild();
    }

    private static bool SameStructure(IReadOnlyList<ModelFan>? incoming, ModelFan[] drawn)
    {
        var count = incoming?.Count ?? 0;
        if (count != drawn.Length) return false;
        for (var i = 0; i < count; i++)
        {
            var a = incoming![i];
            var b = drawn[i];
            if (a.Position != b.Position || a.Slot != b.Slot || a.IsSelected != b.IsSelected || !string.Equals(a.Id, b.Id, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private void Rebuild()
    {
        if (!IsLoaded) return;

        StopSpins();
        _palette = ActualTheme == ElementTheme.Dark ? Palette.Aluminium : Palette.Graphite;
        _scene = new Canvas();
        _minX = _minY = double.MaxValue;
        _maxX = _maxY = double.MinValue;

        var shown = new HashSet<string>(StringComparer.Ordinal);
        switch (Kind)
        {
            case MachineKind.Laptop:
                DrawLaptop(shown);
                break;
            case MachineKind.Handheld:
                DrawHandheld(shown);
                break;
            case MachineKind.SmallFormFactor:
                DrawSmallCase(shown);
                break;
            case MachineKind.MiniPc:
                DrawMiniPc(shown);
                break;
            default:
                DrawTower(shown);
                break;
        }

        // A little air round the drawing so strokes and the shadow never touch the edge.
        const double margin = 12;
        _scene.RenderTransform = new TranslateTransform { X = margin - _minX, Y = margin - _minY };
        _host.Width = _maxX - _minX + (2 * margin);
        _host.Height = _maxY - _minY + (2 * margin);
        _host.Children.Clear();
        _host.Children.Add(_scene);

        // Fans that weren't on the model before fade in where they were put.
        if (_shownFans.Count > 0 || _drawnFans.Length > 0)
        {
            foreach (var id in shown.Except(_shownFans)) FadeIn(id);
        }

        _shownFans = shown;
        var fans = Fans;
        _drawnFans = fans is { Count: > 0 } ? [.. fans] : [];
        _hasDrawn = true;

        var placed = 0;
        for (var i = 0; i < _drawnFans.Length; i++)
        {
            if (_drawnFans[i].Position != FanPosition.None) placed++;
        }

        AutomationProperties.SetName(this, $"{Machines.Name(Kind)} model, {Format.Count(placed, "fan")} placed");
    }

    // ---- Scenes ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A desktop case: the shell, its glass and meshes, and the fans on its own sides. <paramref name="back"/> draws what
    /// lies behind the fans on the floor, <paramref name="parts"/> what lies in front of them, with the fans on it: what
    /// is further back, to the right or lower down goes first.
    /// </summary>
    private void DrawCase(HashSet<string> shown, DesktopCase size, Action back, Action parts)
    {
        var (w, d, h, rim, round, margin, foot) = size;
        var top = size.Top;
        const double z0 = Feet;
        var p = _palette;

        FloorShadow(w, d, round, foot * 0.85);

        // Feet, the two at the back first.
        var floor = new Plane(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0));
        foreach (var y in new[] { round, d - round - foot })
        {
            foreach (var x in new[] { w - round - foot, round }) RaisedRect(floor, x, y, x + foot, y + foot, 12, z0, p.Foot, p.FootLight, p.ShroudDark);
        }

        // Inside, seen through the glass: floor, back wall and the motherboard tray, darker where they meet.
        // Held in from the shell's rounded corners, which would not cover theirs, but no further than its rim does.
        // One piece lies behind all three, or what is behind the machine would show as a hairline where they meet.
        Face(p.Floor, null, new(w - rim, 0, z0), new(w - rim, d - rim, z0), new(0, d - rim, z0), new(0, d - rim, top - rim), new(0, 0, top - rim), new(w - rim, 0, top - rim));
        Face(p.Floor, null, new(0, 0, z0), new(w - rim, 0, z0), new(w - rim, d - rim, z0), new(0, d - rim, z0));
        Face(p.Wall, null, new(0, 0, z0), new(w - rim, 0, z0), new(w - rim, 0, top - rim), new(0, 0, top - rim));
        Face(p.Tray, null, new(0, 0, z0), new(0, d - rim, z0), new(0, d - rim, top - rim), new(0, 0, top - rim));
        if (!IsCompact)
        {
            var k = h / Tower.Height;
            Occlude(new Plane(new(0, 0, z0), new(1, 0, 0), new(0, 1, 0)), 0, w - rim, 0, 80 * k);
            Occlude(new Plane(new(0, 0, z0), new(0, 1, 0), new(1, 0, 0)), 0, d - rim, 0, 60 * k);
            Occlude(new Plane(new(0, 0, z0), new(1, 0, 0), new(0, 0, 1)), 0, w - rim, 0, 70 * k);
            Occlude(new Plane(new(0, 0, top - rim), new(1, 0, 0), new(0, 0, -1)), 0, w - rim, 0, 90 * k);
            Occlude(new Plane(new(0, 0, z0), new(0, 1, 0), new(0, 0, 1)), 0, d - rim, 0, 70 * k);
            Occlude(new Plane(new(0, 0, top - rim), new(0, 1, 0), new(0, 0, -1)), 0, d - rim, 0, 90 * k);
            Occlude(new Plane(new(0, 0, z0), new(0, 0, 1), new(0, 1, 0)), 0, h - rim, 0, 40 * k);
            back();
        }

        FansAt(shown, FanPosition.Bottom);
        parts();

        // The glass, catching a soft reflection, then the shell round it: the two sides in one piece, rounded where
        // they meet, with the window cut out.
        var glass = Face(p.Glass, null, new(w, rim, z0 + rim), new(w, d - rim, z0 + rim), new(w, d - rim, top - rim), new(w, rim, top - rim));
        glass.Opacity = p.GlassOpacity;
        Face(Reflection(), null, new(w, rim, z0 + rim), new(w, d - rim, z0 + rim), new(w, d - rim, top - rim), new(w, rim, top - rim));

        var lid = new Plane(new(0, 0, top), new(1, 0, 0), new(0, 1, 0));
        var down = Recede(lid, 1);
        var window = RoundedOutline(rim, rim, d - round, h - rim, 10, 5).Select(point => new P2(w, point.X) + (down * point.Y)).ToList();
        Sides(null, lid, 1, RoundedOutline(0, 0, w, d, round, 8), down * h, p.ShellLight, p.ShellDark, window);
        AddShape(Polygon(window.Select(point => OnScreen(lid, 1, point)).ToList()), null, p.Edge, 1.2);
        FansAt(shown, FanPosition.Side);

        // Front: a mesh set into the shell.
        const double holes = 11;
        var corner = margin * 0.66;
        var front = new Plane(new(w, d, top), new(-1, 0, 0), new(0, 0, -1));
        Inset(front, margin, margin, w - margin, h - margin, corner);
        if (!IsCompact) Holes(front, margin + holes, w - margin - holes, margin + holes, h - margin - holes);
        FansAt(shown, FanPosition.Front);

        // Top, with a vent and, in front of it, the power button.
        var cover = OnPlane(lid, 1);
        cover.Children.Add(Shape(RoundedRectPath(0, 0, w, d, round), p.Top, null, 0));
        cover.Children.Add(Rim(w, d, round, 1.2));
        var flat = new Plane(new(0, 0, top), new(0, 1, 0), new(1, 0, 0));
        var ventEnd = d - (margin * 2.3);
        Inset(flat, margin, margin, ventEnd, w - margin, corner);
        if (!IsCompact)
        {
            Holes(flat, margin + holes, ventEnd - holes, margin + holes, w - margin - holes);
            var button = Raised(new Plane(new(w / 2, d - (margin * 1.25), top), new(0, 1, 0), new(1, 0, 0)), CircleOutline(new P2(0, 0), margin * 0.375, 32), 2.5, p.Button, p.PartLight, p.PartDark);
            button.Children.Add(Shape(Circle(0, 0, margin * 0.135), Brush(p.Accent), null, 0));

            // The front ports either side of it: two USB-A with their tongues, a USB-C and an audio jack.
            var (row, k) = (d - (margin * 1.25), margin / Tower.Margin);
            var ports = new StringBuilder();
            var tongues = new StringBuilder();
            foreach (var x in new[] { (w / 2) + (22 * k), (w / 2) + (42 * k) })
            {
                ports.Append(Rect(row - (2.6 * k), x, row + (2.6 * k), x + (13 * k), 0.8));
                tongues.Append(Rect(row - (0.4 * k), x + (1.6 * k), row + (1.4 * k), x + (11.4 * k)));
            }

            ports.Append(Rect(row - (1.6 * k), (w / 2) - (32 * k), row + (1.6 * k), (w / 2) - (23 * k), 1.6 * k));
            ports.Append(Circle(row, (w / 2) - (44 * k), 1.8 * k));
            var panel = OnPlane(flat, 1);
            var lips = Shape(ports.ToString(), null, p.Highlight, 1);
            lips.Opacity = 0.5;
            Place(lips, new P2(0.5, -0.5));
            panel.Children.Add(lips);
            panel.Children.Add(Shape(ports.ToString(), p.Mesh, null, 0));
            panel.Children.Add(Shape(tongues.ToString(), p.PartShade, null, 0));
        }

        FansAt(shown, FanPosition.Top);
    }

    private void DrawTower(HashSet<string> shown)
    {
        const double z0 = Feet;
        var p = _palette;

        void Back()
        {
            BackPanel(ioZ0: 300, ports: 5, slotZ0: 88, slots: 8);

            // Two drives on the tray, below the board.
            foreach (var y in new[] { 62.0, 184.0 })
            {
                var drive = RaisedRect(new Plane(new(1, 0, z0), new(0, 1, 0), new(0, 0, 1)), y, 30, y + 100, 76, 4, 8, p.Shroud, p.ShroudLight, p.ShroudDark, p.BoardEdge);
                drive.Children.Add(Shape(Rect(y + 10, 40, y + 64, 66, 2), p.BoardEdge, null, 0));
            }

            Face(p.Board, p.BoardEdge, new(1, 12, z0 + 148), new(1, 256, z0 + 148), new(1, 256, z0 + 453), new(1, 12, z0 + 453));
            BoardParts(
                top: (new(1, 40, z0 + 414), new(13, 150, z0 + 430)),
                rear: (new(1, 22, z0 + 290), new(13, 36, z0 + 430)),
                ssd: (new(1, 44, z0 + 226), new(5, 150, z0 + 236)),
                power: (new(1, 232, z0 + 286), new(10, 246, z0 + 380)));
            Grommets(268, 282, [(180, 250), (272, 342), (364, 434)]);
        }

        void Parts()
        {
            FansAt(shown, FanPosition.Rear);
            GraphicsCard(z0 + 152, height: 34, x1: 130, y1: 314);
            FansAt(shown, FanPosition.GraphicsCard);

            CpuCooler(new(15, 120, z0 + 275), new(135, 170, z0 + 405));
            FansAt(shown, FanPosition.CpuCooler);
            Memory(z0 + 296, z0 + 429, 202, 218);
        }

        DrawCase(shown, Tower, Back, Parts);
    }

    /// <summary>
    /// A small case, of the kind that stands on a desk: a mini-ITX board at the back with the graphics card under it, and
    /// room for a fan on the floor near the front.
    /// </summary>
    private void DrawSmallCase(HashSet<string> shown)
    {
        const double z0 = Feet;
        var p = _palette;

        void Back()
        {
            BackPanel(ioZ0: 106, ports: 4, slotZ0: 12, slots: 3);
            Face(p.Board, p.BoardEdge, new(1, 10, z0 + 98), new(1, 180, z0 + 98), new(1, 180, z0 + 274), new(1, 10, z0 + 274));
            BoardParts(
                top: (new(1, 26, z0 + 236), new(11, 104, z0 + 248)),
                rear: (new(1, 14, z0 + 146), new(11, 25, z0 + 248)),
                ssd: null,
                power: (new(1, 160, z0 + 150), new(9, 172, z0 + 222)));
            Grommets(192, 204, [(112, 162), (186, 236)]);
        }

        void Parts()
        {
            GraphicsCard(z0 + 52, height: 26, x1: 118, y1: 240);
            FansAt(shown, FanPosition.GraphicsCard);
            CpuCooler(new(12, 70, z0 + 140), new(100, 104, z0 + 228));
            FansAt(shown, FanPosition.CpuCooler);
            Memory(z0 + 140, z0 + 260, 134, 146);
        }

        DrawCase(shown, SmallCase, Back, Parts);

        // Left with air round it, so it looks smaller than the tower.
        Reserve(600, 600);
    }

    /// <summary>The inside of a case's back: the board's I/O shield, and the covers of its expansion slots.</summary>
    private void BackPanel(double ioZ0, int ports, double slotZ0, int slots)
    {
        var p = _palette;
        var back = OnPlane(new Plane(new(0, 0.5, Feet), new(1, 0, 0), new(0, 0, 1)), 1);
        back.Children.Add(Shape(Rect(8, ioZ0, 46, ioZ0 + 14 + (ports * 17), 2), p.Board, p.BoardEdge, 0.8));
        var rows = new StringBuilder();
        for (var row = 0; row < ports; row++) rows.Append(Rect(15, ioZ0 + 10 + (row * 17), 39, ioZ0 + 21 + (row * 17), 1.5));
        back.Children.Add(Shape(rows.ToString(), p.Throat, null, 0));
        var covers = new StringBuilder();
        for (var slot = 0; slot < slots; slot++) covers.Append(Rect(8, slotZ0 + (slot * 21), 122, slotZ0 + 12 + (slot * 21), 2));
        back.Children.Add(Shape(covers.ToString(), p.Board, p.BoardEdge, 0.8));
    }

    /// <summary>
    /// What stands on the board round the socket: the power stage's heatsinks along its top and rear edges, an SSD's
    /// heatsink between the cooler and the graphics card, and the main power connector at the board's front edge.
    /// </summary>
    private void BoardParts((V3 Min, V3 Max) top, (V3 Min, V3 Max) rear, (V3 Min, V3 Max)? ssd, (V3 Min, V3 Max) power)
    {
        var p = _palette;
        Heatsink(rear.Min, rear.Max);
        Heatsink(top.Min, top.Max);
        if (ssd is { } drive)
        {
            Box(drive.Min, drive.Max, p.HeatsinkSide, p.HeatsinkSide, p.HeatsinkFront);
            var label = new V3(drive.Max.X, drive.Min.Y + 8, drive.Min.Z + 2.5);
            Stroke(Line(label, label + new V3(0, 30, 0)), p.Fin, 1.4);
        }

        // The plug in its socket, its wires leaving through the tray toward the grommets.
        Box(power.Min, power.Max, p.KeyCap, p.KeySide, p.KeySide);
        var pins = new StringBuilder();
        for (var z = power.Min.Z + 6; z < power.Max.Z - 3; z += 6) pins.Append(Line(new(power.Max.X, power.Min.Y + 3, z), new(power.Max.X, power.Max.Y - 3, z)));
        Stroke(pins.ToString(), p.BoardEdge, 1);
    }

    /// <summary>A finned block on the board, its grooves across its length on the side that faces the glass.</summary>
    private void Heatsink(V3 min, V3 max)
    {
        var p = _palette;
        Box(min, max, p.Heatsink, p.HeatsinkSide, p.HeatsinkFront);
        var grooves = new StringBuilder();
        if (max.Y - min.Y > max.Z - min.Z)
        {
            for (var y = min.Y + 6; y < max.Y - 3; y += 6) grooves.Append(Line(new(max.X, y, min.Z + 2), new(max.X, y, max.Z - 2)));
        }
        else
        {
            for (var z = min.Z + 6; z < max.Z - 3; z += 6) grooves.Append(Line(new(max.X, min.Y + 2, z), new(max.X, max.Y - 2, z)));
        }

        Stroke(grooves.ToString(), p.Fin, 1.3);
    }

    /// <summary>
    /// Cable grommets in the tray just in front of the board, from <paramref name="y0"/> to <paramref name="y1"/>: rubber
    /// lips round dark holes, each from its own <c>Z0</c> to <c>Z1</c> above the floor.
    /// </summary>
    private void Grommets(double y0, double y1, (double Z0, double Z1)[] holes)
    {
        var p = _palette;
        var tray = OnPlane(new Plane(new(0.5, 0, Feet), new(0, 1, 0), new(0, 0, 1)), 1);
        foreach (var (z0, z1) in holes)
        {
            tray.Children.Add(Shape(RoundedRectPath(y0, z0, y1, z1, (y1 - y0) / 2), p.KeyCap, null, 0));
            tray.Children.Add(Shape(RoundedRectPath(y0 + 2.5, z0 + 3, y1 - 2.5, z1 - 3, (y1 - y0 - 5) / 2), p.Throat, null, 0));
        }
    }

    /// <summary>Two sticks of memory standing out of the board, from <paramref name="y0"/> and <paramref name="y1"/> on.</summary>
    private void Memory(double z0, double z1, double y0, double y1)
    {
        if (IsCompact) return;

        var p = _palette;
        foreach (var y in new[] { y0, y1 })
        {
            Box(new(1, y, z0), new(34, y + 6, z1), p.Ram, p.RamSide, p.RamSide);

            // The heat spreader's edge along the top of the stick, and the groove down its face.
            Stroke(Line(new(34, y + 3, z0 + 4), new(34, y + 3, z1 - 4)), p.Ram, 1.4);
            Stroke(Line(new(26, y + 6, z0 + 6), new(26, y + 6, z1 - 6)), p.BoardEdge, 1);
        }
    }

    /// <summary>
    /// A tower cooler: a finned block for its fan to go on the front of. It and the graphics card stay in a thumbnail,
    /// where they are what makes the box read as a computer.
    /// </summary>
    private void CpuCooler(V3 min, V3 max)
    {
        var p = _palette;
        if (!IsCompact) TrayShadow(min.Y, max.Y, min.Z, max.Z);
        Box(min, max, p.Heatsink, p.HeatsinkSide, p.HeatsinkFront);
        if (IsCompact) return;

        var (sides, fronts) = (new StringBuilder(), new StringBuilder());
        for (var z = min.Z + 9; z < max.Z - 3; z += 7)
        {
            sides.Append(Line(new(max.X, min.Y + 2, z), new(max.X, max.Y - 2, z)));
            fronts.Append(Line(new(max.X - 2, max.Y, z), new(min.X + 2, max.Y, z)));
        }

        Stroke(sides.ToString(), p.Fin, 1.6);
        Stroke(fronts.ToString(), p.BoardEdge, 1);
    }

    /// <summary>The soft shadow a part standing on the tray throws on it: below it, and a little toward the back.</summary>
    private void TrayShadow(double y0, double y1, double z0, double z1)
    {
        var tray = OnPlane(new Plane(new(1.5, 0, 0), new(0, 1, 0), new(0, 0, 1)), 1);
        SoftShadow(tray, Math.Max(y0 - 8, 14), z0 - 14, y1 - 10, z1 - 10, 8, 14, _palette.Occlusion.A);
    }

    /// <summary>
    /// A graphics card, held to the back of the case by its bracket: a long shroud, rounded at its ends, with a groove
    /// down its side.
    /// </summary>
    private void GraphicsCard(double z, double height, double x1, double y1)
    {
        const double y0 = 4;
        var p = _palette;
        if (!IsCompact)
        {
            TrayShadow(y0, y1, z, z + height);
            Box(new(6, 1, z - 5), new(x1 + 6, y0, z + height + 5), p.HeatsinkSide, p.HeatsinkFront, p.HeatsinkFront);
        }

        var card = RaisedRect(new Plane(new(0, 0, z), new(1, 0, 0), new(0, 1, 0)), 8, y0, x1, y1, 12, height, p.Shroud, p.ShroudLight, p.ShroudDark, p.BoardEdge);
        if (IsCompact) return;

        card.Children.Add(Shape(RoundedRectPath(16, y0 + 7, x1 - 8, y1 - 8, 8), new SolidColorBrush(p.Occlusion) { Opacity = 0.3 }, null, 0));
        var groove = z + (height * 0.45);
        Stroke(Line(new(x1, y0 + 19, groove), new(x1, y1 - 17, groove)), p.Fin, 1.6);
        Stroke(Line(new(x1, y0 + 19, groove - 1.5), new(x1, y1 - 17, groove - 1.5)), p.BoardEdge, 1);
    }

    /// <summary>
    /// A mini PC: a closed metal box with its ports at the front. It opens only where a fan is or could go: the lid over
    /// the one under it, the side onto the one at the bottom.
    /// </summary>
    private void DrawMiniPc(HashSet<string> shown)
    {
        const double w = MiniWidth, h = MiniHeight, round = MiniRound, top = MiniTop;
        var p = _palette;

        FloorShadow(w, w, round, 20);
        RaisedRect(new Plane(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)), 4, 4, w - 4, w - 4, round - 4, MiniFoot, p.Foot, p.FootLight, p.ShroudDark);

        var lid = new Plane(new(0, 0, top), new(1, 0, 0), new(0, 1, 0));
        var down = Recede(lid, 1);
        var outline = RoundedOutline(0, 0, w, w, round, 10);
        var side = new Plane(new(w, 0, top), new(0, 1, 0), new(0, 0, -1));
        if (!IsCompact && Opens(FanPosition.Bottom))
        {
            const double y0 = round, y1 = w - round, v0 = 9, v1 = h - 5;
            MiniInside(y0, y1, top - v0);
            FansAt(shown, FanPosition.Bottom);

            // The window's sill and far jamb, as thick as the shell.
            const double thick = 2.5, sill = top - v1;
            Face(p.Top, null, new(w, y0, sill), new(w, y1, sill), new(w - thick, y1, sill), new(w - thick, y0, sill));
            Face(p.Right, null, new(w, y0, sill), new(w - thick, y0, sill), new(w - thick, y0, top - v0), new(w, y0, top - v0));

            var window = RoundedOutline(y0, v0, y1, v1, 5, 5).Select(point => new P2(w, point.X) + (down * point.Y)).ToList();
            Sides(null, lid, 1, outline, down * h, p.ShellLight, p.ShellDark, window);
            var glass = OnPlane(side, 1);
            var pane = Shape(Rect(y0, v0, y1, v1, 5), p.Glass, null, 0);
            pane.Opacity = p.GlassOpacity;
            glass.Children.Add(pane);
            glass.Children.Add(Shape(Rect(y0, v0, y1, v1, 5), Reflection(), p.Edge, 1));
        }
        else
        {
            Sides(null, lid, 1, outline, down * h, p.ShellLight, p.ShellDark);
            if (!IsCompact)
            {
                var vents = new StringBuilder();
                for (var y = round + 4; y < w - round - 4; y += 7) vents.Append(Rect(y, 18, y + 3.2, h - 12, 1.6));
                Cutouts(OnPlane(side, 1), vents.ToString());
            }
        }

        // The joint between the lid and the body.
        if (!IsCompact) Seam(OnPlane(lid, 1), outline, down * 5);

        // Front, from the left: two USB-A with their tongues, a USB-C, an audio jack and the power button. In a
        // thumbnail the USB-A and the button stay, larger: they are what makes the box read as a computer.
        const double row = 29;
        var front = new Plane(new(w, w, top), new(-1, 0, 0), new(0, 0, -1));
        var panel = OnPlane(front, 1);
        if (IsCompact)
        {
            panel.Children.Add(Shape(Rect(26, row - 5, 44, row + 5, 1) + Rect(52, row - 5, 70, row + 5, 1), p.Mesh, null, 0));
            panel.Children.Add(Shape(Circle(94, row, 8), p.Mesh, null, 0));
            panel.Children.Add(Shape(Circle(94, row, 4.5), Brush(p.Accent), null, 0));
        }
        else
        {
            var ports = new StringBuilder();
            var tongues = new StringBuilder();
            foreach (var x in new[] { 26.0, 44.0 })
            {
                ports.Append(Rect(x, row - 3, x + 14, row + 3, 0.8));
                tongues.Append(Rect(x + 1.6, row - 1.6, x + 12.4, row + 0.2));
            }

            ports.Append(Rect(62, row - 1.8, 72, row + 1.8, 1.8)).Append(Circle(79, row, 2.1));
            Cutouts(panel, ports.ToString());
            panel.Children.Add(Shape(tongues.ToString(), p.PartShade, null, 0));

            // The button stands in a well of its own.
            var power = new P2(97, row);
            Cutouts(panel, Circle(power.X, power.Y, 5.6));
            var button = Raised(front, CircleOutline(power, 4.5, 32), 0.8, p.Button, p.PartLight, p.PartDark);
            button.Children.Add(Shape(Circle(power.X, power.Y, 1.5), Brush(p.Accent), null, 0));
        }

        var opening = "";
        P2 middle = default;
        var radius = 0.0;
        if (Opens(FanPosition.Top))
        {
            var fan = Mount(FanPosition.Top, 0)!.Value;
            middle = new P2(fan.Surface.Origin.X, fan.Surface.Origin.Y);
            radius = fan.Size * Opening;
            opening = Circle(middle.X, middle.Y, radius);
            OnPlane(lid, 1).Children.Add(Shape(opening, p.KeySide, null, 0));
        }

        FansUnder(
            shown,
            () =>
            {
                // Path markup fills even-odd, so the opening is cut out of the lid and the fan shows through it.
                var cover = OnPlane(lid, 1);
                cover.Children.Add(Shape(RoundedRectPath(0, 0, w, w, round) + opening, p.Top, null, 0));
                cover.Children.Add(Rim(w, w, round, 1.2));
                if (IsCompact) return;

                // A soft chamfer just inside the edge, catching the light.
                var chamfer = Shape(RoundedRectPath(3, 3, w - 3, w - 3, round - 3), null, p.Highlight, 0.9);
                chamfer.Opacity = 0.45;
                cover.Children.Add(chamfer);
                if (opening.Length == 0) return;

                // The lid's thickness, seen on the far side of the opening: what its lower edge leaves uncovered. An open
                // slot goes without: its dashed edge lies there, and wouldn't show on aluminium.
                if ((Fans ?? []).Any(fan => fan.Position == FanPosition.Top))
                {
                    var wall = Shape(Circle(0, 0, radius) + Lens(radius, down * 2), p.Left, null, 0);
                    Place(wall, middle);
                    cover.Children.Add(wall);
                }

                OpeningLips(cover, opening);
            },
            FanPosition.Top);

        // Left with air round it, so it looks smaller than the small case; less in a thumbnail, which has none to spare.
        var room = IsCompact ? 270 : 320;
        Reserve(room, room);
    }

    /// <summary>
    /// What shows of a mini PC's inside through its side, between <paramref name="y0"/> and <paramref name="y1"/> and up
    /// to <paramref name="top"/>: the floor and the back wall, darker where they meet and under the lid. No further than
    /// the view reaches, so nothing sticks out past the rounded shell.
    /// </summary>
    private void MiniInside(double y0, double y1, double top)
    {
        const double w = MiniWidth, z0 = MiniFoot, deep = 50;
        var p = _palette;
        var near = w - y0;

        // Behind both, so what is behind the machine doesn't show as a hairline where they meet.
        Face(p.Floor, null, new(w, y0, z0), new(near, 0, z0), new(near, 0, top), new(deep, 0, top), new(deep, y1, z0), new(w, y1, z0));
        Face(p.Floor, null, new(w, y0, z0), new(near, 0, z0), new(deep, 0, z0), new(deep, y1, z0), new(w, y1, z0));
        Face(p.Wall, null, new(near, 0, z0), new(deep, 0, z0), new(deep, 0, top), new(near, 0, top));
        Occlude(new Plane(new(deep, 0, z0), new(1, 0, 0), new(0, 1, 0)), 0, near - deep, 0, 34);
        Occlude(new Plane(new(deep, 0, z0), new(1, 0, 0), new(0, 0, 1)), 0, near - deep, 0, 16);
        Occlude(new Plane(new(w, 0, top), new(0, 1, 0), new(0, 0, -1)), y0, y1, 0, 20);
    }

    /// <summary>Holes in a face, as path markup, each with its lower edge lit.</summary>
    private void Cutouts(Canvas face, string holes)
    {
        var lips = Shape(holes, null, _palette.Highlight, 0.9);
        lips.Opacity = 0.5;
        Place(lips, new P2(0.4, 0.5));
        face.Children.Add(lips);
        face.Children.Add(Shape(holes, _palette.Mesh, null, 0));
    }

    /// <summary>Whether a place has a fan to show, or offers a slot for one.</summary>
    private bool Opens(FanPosition position) =>
        (Fans ?? []).Any(fan => fan.Position == position) || (!IsCompact && (OpenPositions ?? []).Contains(position));

    /// <summary>The edges of round openings cut in a lid: the near lip is lit, the far one falls into shadow.</summary>
    private void OpeningLips(Canvas lid, string openings)
    {
        var lip = Shape(openings, null, _palette.Highlight, 1.2);
        lip.Opacity = 0.6;
        Place(lip, new P2(0.5, 0.6));
        lid.Children.Add(lip);
        lid.Children.Add(Shape(openings, null, new SolidColorBrush(_palette.Occlusion) { Opacity = 0.5 }, 0.8));
    }

    private void DrawLaptop(HashSet<string> shown)
    {
        const double w = LaptopWidth, d = LaptopDepth, h = LaptopBase;
        var p = _palette;
        const double hinge = 12;

        FloorShadow(w, d, 18, 34);

        // Base, its sides first. The deck goes on over the fans, which turn under a grille near the hinge.
        var deck = new Plane(new(0, 0, h), new(1, 0, 0), new(0, 1, 0));
        var body = OnPlane(deck, 1);

        // Rounder toward the user than at the hinge, where the lid is as wide as the base.
        var outline = RoundedOutline(0, 0, w, d, 18, 8, farRadius: 6);
        Sides(body, deck, 1, outline, Recede(deck, 1) * h, p.ShellLight, p.ShellDark);
        Seam(body, outline, Recede(deck, 1) * (h * 0.62));

        // A round opening over each fan's bay, the same size as a fan's throat, dark down to the floor of the base.
        var openings = string.Concat(Machines.Positions(MachineKind.Laptop).Select(position =>
        {
            var fan = Mount(position, 0)!.Value;
            return Circle(fan.Surface.Origin.X, fan.Surface.Origin.Y, fan.Size * Opening);
        }));
        if (!IsCompact) body.Children.Add(Shape(openings, p.KeySide, null, 0));

        FansUnder(
            shown,
            () =>
            {
                // Path markup fills even-odd, so the openings are cut out of the deck and the fans show through them.
                var top = OnPlane(deck, 1);
                top.Children.Add(Shape(Outline(outline) + (IsCompact ? "" : openings), p.Top, null, 0));
                top.Children.Add(Shape(Outline(RoundedOutline(0.6, 0.6, w - 0.6, d - 0.6, 17.4, 8, farRadius: 5.4)), null, p.Highlight, 1.2));
                if (!IsCompact)
                {
                    OpeningLips(top, openings);
                    Occlude(new Plane(new(0, hinge, h), new(1, 0, 0), new(0, 1, 0)), 0.6, w - 0.6, 0, 14);
                }

                // The lid stands on the deck, in front of the strip behind the hinge.
                DrawLid(hinge);

                RaisedRect(deck, 28, hinge, w - 28, hinge + 7, 4, 4, p.Left, p.PartLight, p.PartDark);
                if (!IsCompact) DrawKeyboard(deck);
            },
            FanPosition.Left,
            FanPosition.Center,
            FanPosition.Right);

        if (IsCompact) return;

        // Exhaust slits on the left side, and the ports in front of them: USB-C, USB-A and the audio jack.
        var side = OnPlane(new Plane(new(w, 0, h), new(0, 1, 0), new(0, 0, -1)), 1);
        var slits = new StringBuilder();
        for (var y = 24.0; y < 110; y += 9) slits.Append(Rect(y, 4, y + 5, 9, 1));
        Cutouts(side, slits + Rect(128, 5.4, 137, 8.6, 1.6) + Rect(146, 4.4, 160, 9.6, 0.6) + Circle(172, 7, 1.9));
        side.Children.Add(Shape(Rect(147.5, 5.6, 158.5, 7.2), p.PartShade, null, 0));
    }

    /// <summary>A laptop's lid: a thin rounded slab leaning back from the hinge, its screen toward the viewer.</summary>
    private void DrawLid(double hinge)
    {
        const double w = LaptopWidth;
        var p = _palette;
        var tilt = LidTiltDegrees * Math.PI / 180;
        var up = new V3(0, -Math.Sin(tilt), Math.Cos(tilt));
        var lid = new Plane(new V3(w, hinge, LaptopBase) + (up * LidLength), new(-1, 0, 0), up * -1);
        const double thick = 7;
        var panel = OnPlane(lid, 1);
        var outline = RoundedOutline(0, 0, w, LidLength, 3, 6, farRadius: 12);
        Sides(panel, lid, 1, outline, Recede(lid, 1) * thick, p.LidLight, p.LidDark);
        panel.Children.Add(Shape(Outline(outline), p.Right, p.Edge, 1));

        // The display inside its bezel, with a soft sheen across the glass, and the camera above it.
        panel.Children.Add(Shape(RoundedRectPath(9, 9, w - 9, LidLength - 14, 6), p.Screen, p.KeySide, 1.4));
        panel.Children.Add(Shape(RoundedRectPath(9.8, 9.8, w - 9.8, LidLength - 14.8, 5.2), Reflection(), null, 0));
        if (!IsCompact)
        {
            panel.Children.Add(Shape(Circle(w / 2, 4.6, 1.7), p.KeySide, null, 0));
            panel.Children.Add(Shape(Circle((w / 2) - 0.5, 4.1, 0.5), p.Highlight, null, 0));
        }
    }

    /// <summary>
    /// Keys standing in a shallow well on the deck, in the rows of a real keyboard, and the touchpad set into it.
    /// </summary>
    private void DrawKeyboard(Plane deck)
    {
        var p = _palette;
        OnPlane(deck, 1).Children.Add(Shape(Rect(32, 78, 304, 171, 5), p.KeyWell, null, 0));

        // Each row's keys from the left, which is where x is largest, in widths of a letter key; all rows add up to 15.
        const double left = 300, unit = 17.8, gap = 3;
        (double Height, double[] Widths)[] rows =
        [
            (8, [.. Enumerable.Repeat(15 / 14d, 14)]),
            (12.4, [.. Enumerable.Repeat(1d, 13), 2]),
            (12.4, [1.5, .. Enumerable.Repeat(1d, 12), 1.5]),
            (12.4, [1.75, .. Enumerable.Repeat(1d, 11), 2.25]),
            (12.4, [2.25, .. Enumerable.Repeat(1d, 10), 2.75]),
            (12.4, [1.25, 1.25, 1.25, 6.25, 1.25, 1.25, 1.25, 1.25]),
        ];
        var keys = new StringBuilder();
        var y = 82.0;
        foreach (var (height, widths) in rows)
        {
            var x = left;
            foreach (var width in widths)
            {
                keys.Append(Rect(x - (width * unit) + gap, y, x, y + height, 2.2));
                x -= width * unit;
            }

            y += height + gap;
        }

        var keyTops = deck with { Origin = deck.Origin + new V3(0, 0, 1.6) };
        var keyboard = OnPlane(keyTops, 1);
        var sides = Shape(keys.ToString(), p.KeySide, null, 0);
        Place(sides, Recede(keyTops, 1) * 1.6);
        keyboard.Children.Add(sides);
        keyboard.Children.Add(Shape(keys.ToString(), p.KeyCap, null, 0));

        // Each key catches the light along its far edge.
        var glints = Shape(keys.ToString(), null, p.Highlight, 0.7);
        glints.Opacity = 0.35;
        Place(glints, new P2(0, -0.4));
        keyboard.Children.Add(glints);
        Inset(deck, 110, 178, 226, 223, 5);
    }

    private void DrawHandheld(HashSet<string> shown)
    {
        const double depth = HandheldDepth, width = HandheldWidth, t = HandheldThickness;
        var p = _palette;

        FloorShadow(depth, width, 48, 30);

        // The shoulder buttons, on the far edge behind the sticks: only their backs show past the body, whose corners
        // they follow, tapering into it at both ends.
        const double round = 48, proud = 5;
        var shoulder = new Plane(new(0, 0, t * 0.3), new(1, 0, 0), new(0, 1, 0));
        var bumper = Enumerable.Range(0, 6)
            .Select(i => (Angle: (180 + (4 * i)) * Math.PI / 180, Radius: round + proud - (1.7 * Math.Max(0, i - 2))))
            .Select(at => new P2(round, round) + (new P2(Math.Cos(at.Angle), Math.Sin(at.Angle)) * at.Radius))
            .Concat((P2[])[new(round, 30), new(round, 80), new(0, 88), new(-proud + 1.5, 86), new(-proud, 82)])
            .ToList();
        foreach (var button in new[] { bumper, bumper.Select(point => point with { Y = width - point.Y }).ToList() })
        {
            Raised(shoulder, button, t * 0.6, p.Key, p.PartLight, p.PartDark);
        }

        // A rounded slab of two halves, the seam between them running round its side.
        var top = new Plane(new(0, 0, t), new(1, 0, 0), new(0, 1, 0));
        var outline = RoundedOutline(0, 0, depth, width, round, 14);
        Sides(null, top, 1, outline, Recede(top, 1) * t, p.ShellLight, p.ShellDark);
        var face = OnPlane(top, 1);
        Seam(face, outline, Recede(top, 1) * (t * 0.55));
        face.Children.Add(Shape(RoundedRectPath(0, 0, depth, width, round), p.Top, null, 0));
        face.Children.Add(Rim(depth, width, round, 1.4));

        // A soft chamfer just inside the edge, catching the light.
        var chamfer = Shape(RoundedRectPath(3.5, 3.5, depth - 3.5, width - 3.5, 44.5), null, p.Highlight, 0.9);
        chamfer.Opacity = 0.45;
        face.Children.Add(chamfer);

        face.Children.Add(Shape(RoundedRectPath(7, 60, 111, 230, 9), p.Right, p.Edge, 1));
        face.Children.Add(Shape(RoundedRectPath(12, 66, 106, 224, 5), p.Screen, p.KeySide, 1.2));

        if (!IsCompact)
        {
            // The speakers, in the edge toward the user.
            var slots = new StringBuilder();
            foreach (var start in new[] { 58.0, 208.0 })
            {
                for (var i = 0; i < 6; i++) slots.Append(Rect(start + (i * 4.6), 3.2, start + (i * 4.6) + 2, 8, 1));
            }

            Cutouts(OnPlane(new Plane(new(depth, 0, t), new(0, 1, 0), new(0, 0, -1)), 1), slots.ToString());

            // The view and menu buttons, by the screen's ends.
            foreach (var y in new[] { 52.0, 238.0 })
            {
                Raised(top, RoundedOutline(53, y - 2, 63, y + 2, 2, 4), 1.2, p.Button, p.PartLight, p.PartDark);
            }
        }

        // Sticks, d-pad and face buttons, standing off the face: kept even in a thumbnail, they are what makes it
        // read as a handheld.
        foreach (var (x, y) in new[] { (38.0, 34.0), (84.0, 258.0) })
        {
            face.Children.Add(Shape(Circle(x, y, 15), p.Key, null, 0));
            face.Children.Add(Shape(Circle(x - 1, y - 1, 13), new SolidColorBrush(p.Occlusion) { Opacity = 0.35 }, null, 0));
            Raised(top, CircleOutline(new P2(x, y), 6, 24), 5, p.PartShade, p.PartLight, p.PartDark);
            var stick = Raised(top with { Origin = top.Origin + new V3(0, 0, 5) }, CircleOutline(new P2(x, y), 10.5, 32), 2.5, p.Button, p.PartLight, p.PartDark);
            stick.Children.Add(Shape(Circle(x, y, 7), new SolidColorBrush(p.Occlusion) { Opacity = 0.22 }, null, 0));
        }

        // The pad's bars share one layer, sides first, so it stands as a single cross.
        var padTop = top with { Origin = top.Origin + new V3(0, 0, 2.5) };
        var pad = OnPlane(padTop, 1);
        foreach (var (x0, y0, x1, y1) in new[] { (78.0, 19.0, 88.0, 47.0), (69.0, 28.0, 97.0, 38.0) })
        {
            Sides(pad, padTop, 1, RoundedOutline(x0, y0, x1, y1, 2, 4), Recede(padTop, 1) * 2.5, p.PartLight, p.PartDark);
        }

        pad.Children.Add(Shape("M80,19 H86 A2,2 0 0 1 88,21 V28 H95 A2,2 0 0 1 97,30 V36 A2,2 0 0 1 95,38 H88 V45 A2,2 0 0 1 86,47 H80 A2,2 0 0 1 78,45 V38 H71 A2,2 0 0 1 69,36 V30 A2,2 0 0 1 71,28 H78 V21 A2,2 0 0 1 80,19 Z", p.Button, null, 0));

        foreach (var (x, y) in new[] { (34.0, 246.0), (23.0, 257.0), (45.0, 257.0), (34.0, 268.0) })
        {
            Raised(top, CircleOutline(new P2(x, y), 5.6, 24), 2.5, p.Button, p.PartLight, p.PartDark);
        }

        // The fans sit behind the display, so they show through it, dimmed, under the glass's sheen.
        FansUnder(
            shown,
            () =>
            {
                var glass = OnPlane(top, 1);
                var screen = Shape(RoundedRectPath(12, 66, 106, 224, 5), p.Screen, null, 0);
                screen.Opacity = p.ScreenOpacity;
                glass.Children.Add(screen);
                glass.Children.Add(Shape(RoundedRectPath(12.6, 66.6, 105.4, 223.4, 4.4), Reflection(), null, 0));
            },
            FanPosition.Left,
            FanPosition.Center,
            FanPosition.Right);
    }

    // ---- Fans and open slots ---------------------------------------------------------------------------------------

    /// <summary>
    /// Where a place's fan goes: the surface it's mounted on (origin under the fan's center), its size and thickness in
    /// mm, and how much of that thickness stands proud of the surface: none of it behind glass or a screen.
    /// </summary>
    private readonly record struct FanMount(Plane Surface, double Size, double Depth, double Lift)
    {
        /// <summary>The plane of the fan's own face.</summary>
        public Plane Face => Surface with { Origin = Surface.Origin + (Normal(Surface) * Lift) };

        /// <summary>How much of the fan's sides shows: what stands proud, or all of them through the glass.</summary>
        public double Body => Lift > 0 ? Lift : Depth;
    }

    private FanMount? Mount(FanPosition position, int slot)
    {
        if (slot < 0 || slot >= Machines.Capacity(Kind, position)) return null;

        var front = (U: new V3(-1, 0, 0), V: new V3(0, 0, -1));
        var flat = (U: new V3(0, 1, 0), V: new V3(1, 0, 0));
        var side = (U: new V3(0, 1, 0), V: new V3(0, 0, -1));
        const double z0 = Feet, caseFan = 20;
        var (tower, small) = (Tower, SmallCase);

        // Slots count from the top down the front, and from the back forward everywhere else.
        (V3 Origin, (V3 U, V3 V) Axes, double Size, double Depth, double Lift)? mount = (Kind, position) switch
        {
            (MachineKind.Tower, FanPosition.Front) => (new(tower.Width / 2, tower.Depth, z0 + 430 - (slot * 150)), front, 118, caseFan, OuterLift),
            (MachineKind.Tower, FanPosition.Top) => (new(tower.Width / 2, 125 + (slot * 140), tower.Top), flat, 118, caseFan, OuterLift),
            (MachineKind.Tower, FanPosition.Rear) => (new(130, 0, z0 + 370), front, 118, caseFan, caseFan),
            (MachineKind.Tower, FanPosition.Bottom) => (new(130, 85 + (slot * 127), z0), flat, 118, caseFan, caseFan),
            (MachineKind.Tower, FanPosition.Side) => (new(tower.Width + 0.5, 160 + (slot * 170), z0 + 190), side, 118, caseFan, 0),
            (MachineKind.Tower, FanPosition.CpuCooler) => (new(75, 170, z0 + 340), front, 118, caseFan, caseFan),
            (MachineKind.Tower, FanPosition.GraphicsCard) => (new(69, 60 + (slot * 98), z0 + 186), flat, 92, 8, 8),
            (MachineKind.SmallFormFactor, FanPosition.Front) => (new(small.Width / 2, small.Depth, z0 + 158), front, 118, caseFan, OuterLift),
            (MachineKind.SmallFormFactor, FanPosition.Top) => (new(small.Width / 2, 107 + (slot * 124), small.Top), flat, 118, caseFan, OuterLift),
            (MachineKind.SmallFormFactor, FanPosition.Bottom) => (new(92, 238, z0), flat, 118, caseFan, caseFan),
            (MachineKind.SmallFormFactor, FanPosition.CpuCooler) => (new(56, 104, z0 + 184), front, 84, 15, 15),
            (MachineKind.SmallFormFactor, FanPosition.GraphicsCard) => (new(63, 43 + (slot * 72), z0 + 78), flat, 66, 6, 6),
            (MachineKind.MiniPc, FanPosition.Top) => (new(MiniWidth / 2, MiniWidth / 2, MiniTop), flat, 88, 8, 0),
            (MachineKind.MiniPc, FanPosition.Bottom) => (new(MiniWidth - 30, 42, MiniFoot + 1), flat, 48, 9, 9),
            (MachineKind.Laptop, FanPosition.Left) => (new(237, 48, LaptopBase), flat, 50, 5, 0),
            (MachineKind.Laptop, FanPosition.Center) => (new(165, 48, LaptopBase), flat, 50, 5, 0),
            (MachineKind.Laptop, FanPosition.Right) => (new(93, 48, LaptopBase), flat, 50, 5, 0),

            // These lie below the glass, so they look 5 mm further along than they are.
            (MachineKind.Handheld, FanPosition.Left) => (new(36, 87, HandheldThickness - 2), flat, 40, 2, 0),
            (MachineKind.Handheld, FanPosition.Center) => (new(36, 140, HandheldThickness - 2), flat, 40, 2, 0),
            (MachineKind.Handheld, FanPosition.Right) => (new(36, 193, HandheldThickness - 2), flat, 40, 2, 0),
            _ => null,
        };

        return mount is { } m ? new FanMount(new Plane(m.Origin, m.Axes.U, m.Axes.V), m.Size, m.Depth, m.Lift) : null;
    }

    /// <summary>
    /// Draws the placed fans of these places, and their open slots, at this point in the back-to-front order: a slot
    /// inside the case is seen through the glass and hidden by the panels, like a fan there would be.
    /// </summary>
    private void FansAt(HashSet<string> shown, params FanPosition[] positions) => FansUnder(shown, null, positions);

    /// <summary>
    /// Like <see cref="FansAt"/>, with <paramref name="cover"/> drawn over the fans and slot outlines but under the
    /// pluses: fans behind a screen show through it, while the places to click stay sharp.
    /// </summary>
    private void FansUnder(HashSet<string> shown, Action? cover, params FanPosition[] positions)
    {
        // What lies flat goes first, so no shadow or open slot is drawn over the fan next to it.
        var fans = (Fans ?? []).Where(fan => positions.Contains(fan.Position)).OrderBy(fan => fan.Slot).ToList();
        foreach (var fan in fans)
        {
            if (Mount(fan.Position, fan.Slot) is { Lift: > 0 } mount) CastShadow(mount, fan.Id);
        }

        var pluses = new List<Action>();
        if (!IsCompact && OpenPositions is { Count: > 0 } open)
        {
            foreach (var position in positions.Where(open.Contains))
            {
                for (var slot = 0; Mount(position, slot) is { } mount; slot++)
                {
                    if (fans.Any(fan => fan.Position == position && fan.Slot == slot)) continue;
                    pluses.Add(DrawSlot(mount.Surface, mount.Size, new FanPlace(position, slot), isCovered: cover is not null));
                }
            }
        }

        foreach (var fan in fans)
        {
            if (Mount(fan.Position, fan.Slot) is not { } mount) continue;
            DrawFan(mount, fan);
            shown.Add(fan.Id);
        }

        cover?.Invoke();
        foreach (var plus in pluses) plus();
    }

    /// <summary>
    /// Whether a place sits against the dark inside of the machine rather than its outer shell; it decides which
    /// shade of the accent reads there.
    /// </summary>
    private bool IsInside(FanPosition position) =>
        Kind is MachineKind.Handheld or MachineKind.Laptop or MachineKind.MiniPc
        || position is FanPosition.Rear or FanPosition.Bottom or FanPosition.Side or FanPosition.CpuCooler or FanPosition.GraphicsCard;

    /// <summary>
    /// A fan as the icon draws it, as a solid: a frame with sides, a throat that runs back to the far opening, the
    /// blades a little way in over their own shadow, and the hub standing out of them.
    /// </summary>
    private void DrawFan(FanMount mount, ModelFan fan)
    {
        var p = _palette;
        var plane = mount.Face;
        var scale = mount.Size / FanUnits;

        var group = OnPlane(plane, scale);
        group.Tag = fan.Id;

        // The way back through the fan, in its own units: one step per mm, and the whole thickness.
        var through = Recede(plane, scale) * mount.Depth;
        var inward = through.Unit;

        // The sides, with the waist between the frame's two flanges where it is thick enough to have one.
        var outline = RoundedOutline(-50, -50, 50, 50, 14, 8);
        var body = Recede(plane, scale) * mount.Body;
        Sides(group, plane, scale, outline, body, p.FanSideLight, p.FanSideDark);
        if (mount.Body >= 12)
        {
            Seam(group, outline, body * 0.28);
            Seam(group, outline, body * 0.74);
        }

        // The throat: the wall running back, and the far opening seen through it.
        var throat = Shape(Circle(0, 0, 44), ThroatWall(plane, through), null, 0);
        group.Children.Add(throat);
        if (Lens(43, through * 0.9) is { } far)
        {
            group.Children.Add(Shape(far, new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = p.FloorLit, Offset = 0 },
                    new GradientStop { Color = p.FloorDeep, Offset = 1 },
                },
            }, null, 0));
        }

        Path? shadow = null;
        Path? thickness = null;
        var (tip, root) = fan.IsSelected ? (p.FanAccent, Darker(p.FanAccent, 0.72)) : (p.BladeTip, p.BladeRoot);
        if (!IsCompact)
        {
            shadow = Shape(BladeData, p.BladeShadow, null, 0);
            shadow.Data.Transform = new ScaleTransform { ScaleX = 0.92, ScaleY = 0.92 };
            Place(shadow, through * 0.42);
            group.Children.Add(shadow);

            // The blades and, just behind them, the same shape darker: their thickness. Shaded from the hub out, so the
            // light on them stays put while they turn.
            thickness = Shape(BladeData, Brush(Darker(root, 0.6)), null, 0);
            Place(thickness, (through * 0.16) + (inward * 1.6));
            group.Children.Add(thickness);
        }

        var blades = Shape(BladeData, new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop { Color = root, Offset = 0.3 },
                new GradientStop { Color = tip, Offset = 0.95 },
            },
        }, null, 0);
        Place(blades, through * 0.16);
        group.Children.Add(blades);

        // The frame's face goes on over them with the throat cut out of it, so its near lip hides what lies behind.
        var frame = Shape(RoundedRectPath(-50, -50, 50, 50, 14) + Circle(0, 0, 43), p.FanFrame, null, 0);
        group.Children.Add(frame);
        group.Children.Add(Shape(Circle(0, 0, 44), null, new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 2.2));
        group.Children.Add(fan.IsSelected
            ? Shape(RoundedRectPath(-50, -50, 50, 50, 14), null, Brush(p.FanAccent), 6)
            : Shape(RoundedRectPath(-49.2, -49.2, 49.2, 49.2, 13.2), null, p.FanEdge, 1.2));

        // Screws, each sunk in its own hole.
        foreach (var (x, y) in new[] { (-40.5, -40.5), (40.5, -40.5), (40.5, 40.5), (-40.5, 40.5) })
        {
            group.Children.Add(Shape(Circle(x, y, 4.2), p.Screw, null, 0));
            group.Children.Add(Shape(Circle(x + (inward.X * 0.8), y + (inward.Y * 0.8), 2.4), p.Throat, null, 0));
        }

        // The hub, a short drum standing out of the blades.
        var hub = through * 0.05;
        Sides(group, plane, scale, CircleOutline(hub, 13, 32), (through * 0.14) + (inward * 1.6), p.HubSideLight, p.HubSideDark);
        group.Children.Add(Shape(Circle(hub.X, hub.Y, 13), p.Hub, null, 0));
        group.Children.Add(Shape(Circle(hub.X, hub.Y, 6), p.HubCenter, null, 0));
        group.Children.Add(Shape(Circle(hub.X - (inward.X * 0.6), hub.Y - (inward.Y * 0.6), 2.6), p.HubCap, null, 0));

        // The frame and the throat take the click for the whole fan: a canvas has no area of its own to hit.
        group.IsHitTestVisible = true;
        frame.IsHitTestVisible = true;
        throat.IsHitTestVisible = true;
        group.Tapped += (_, e) =>
        {
            e.Handled = true;
            FanClicked?.Invoke(this, fan.Id);
        };

        if (IsCompact)
            Spin(fan, blades);
        else
            Spin(fan, blades, thickness!, shadow!);
    }

    /// <summary>The soft shadow a fan throws on what it's mounted on, away from the light.</summary>
    private void CastShadow(FanMount mount, string fanId)
    {
        var normal = Normal(mount.Surface);
        var along = (Light * -1) + (normal * Light.Dot(normal));
        var fall = new P2(along.Dot(mount.Surface.U), along.Dot(mount.Surface.V)) * (mount.Lift * 0.5);
        var half = mount.Size / 2;
        var layer = OnPlane(mount.Surface, 1);
        layer.Tag = fanId;
        SoftShadow(layer, fall.X - half, fall.Y - half, fall.X + half, fall.Y + half, mount.Size * 0.14, mount.Lift * 0.55, _palette.CastAlpha);
    }

    /// <summary>The throat's inner wall, lit where it faces up: shaded across the way back, like the icon's.</summary>
    private Brush ThroatWall(Plane plane, P2 through)
    {
        var across = new P2(-through.Y, through.X).Unit;
        var down = (Direction(plane.U).Y * across.X) + (Direction(plane.V).Y * across.Y);
        if (down < 0) across *= -1;

        return new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - (0.5 * across.X), 0.5 - (0.5 * across.Y)),
            EndPoint = new Point(0.5 + (0.5 * across.X), 0.5 + (0.5 * across.Y)),
            GradientStops =
            {
                new GradientStop { Color = _palette.WallDeep, Offset = 0 },
                new GradientStop { Color = _palette.WallLit, Offset = 1 },
            },
        };
    }

    /// <summary>
    /// An open slot: a dashed outline lying on its face. Returns the drawing of its plus, upright over the center, and
    /// of the outline too if the slot <paramref name="isCovered"/>, for the caller to paint once what covers it is down.
    /// </summary>
    private Action DrawSlot(Plane plane, double size, FanPlace place, bool isCovered)
    {
        var p = _palette;
        var position = place.Position;
        var accent = p.AccentOn(darkSurface: !p.IsLight || IsInside(position));
        var group = OnPlane(plane, size / FanUnits);
        var fill = new SolidColorBrush(accent) { Opacity = 0.16 };
        var area = Shape(RoundedRectPath(-50, -50, 50, 50, 14), fill, null, 0);
        area.IsHitTestVisible = true;
        group.Children.Add(area);

        // A laptop's deck and a mini PC's lid hide the slot's square; the round opening takes the dashed edge instead.
        var isRound = Kind == MachineKind.Laptop || (Kind == MachineKind.MiniPc && position == FanPosition.Top);
        var weight = Math.Max(1.8, size * (isRound ? 0.024 : 0.032));
        var edge = isRound
            ? CircleOutline(new P2(0, 0), (size * Opening) - (weight * 1.4), 64)
            : RoundedOutline(-size * 0.48, -size * 0.48, size * 0.48, size * 0.48, size * 0.12, 8);
        if (!isCovered) Dashed(plane, edge, accent, weight);

        group.IsHitTestVisible = true;
        group.PointerEntered += (_, _) =>
        {
            fill.Opacity = 0.34;
            SlotHovered?.Invoke(this, position);
        };
        group.PointerExited += (_, _) =>
        {
            fill.Opacity = 0.16;
            SlotHovered?.Invoke(this, FanPosition.None);
        };
        group.Tapped += (_, e) =>
        {
            e.Handled = true;
            SlotClicked?.Invoke(this, place);
        };
        ToolTipService.SetToolTip(group, $"Place here: {Machines.Label(position)}");

        // On a top face a plus drawn in the plane would skew into an ×, so it is drawn flat to the screen, sized
        // from the slot so it weighs the same on every machine.
        var center = Project(plane.Origin);
        var arm = size * 0.1;
        return () =>
        {
            if (isCovered) Dashed(plane, edge, accent, weight);
            var plus = AddShape(
                $"M{N(center.X - arm)},{N(center.Y)} H{N(center.X + arm)} M{N(center.X)},{N(center.Y - arm)} V{N(center.Y + arm)}",
                null,
                Brush(accent),
                size * 0.038);
            plus.StrokeStartLineCap = plus.StrokeEndLineCap = PenLineCap.Round;
        };
    }

    /// <summary>
    /// A dashed line round an outline on a plane. Drawn flat to the screen, so it weighs the same on every side, with a
    /// whole number of dashes, so none is cut short where the line closes.
    /// </summary>
    private void Dashed(Plane plane, List<P2> outline, Color color, double weight)
    {
        var points = outline.Select(point => OnScreen(plane, 1, point)).ToList();
        var length = points.Select((point, i) => new P2(point.X - points[(i + 1) % points.Count].X, point.Y - points[(i + 1) % points.Count].Y).Length).Sum();
        var period = length / Math.Round(length / (weight * 5)) / weight;
        var line = AddShape(Polygon(points), null, Brush(color), weight);

        // The round caps add half the line's weight to each end of a dash.
        line.StrokeDashArray = [period * 0.42, period * 0.58];
        line.StrokeDashCap = PenLineCap.Round;
    }

    // ---- Solids ----------------------------------------------------------------------------------------------------

    // Light from above, a little from the glass side and less from the front: tops brightest, fronts darkest.
    private static readonly V3 Light = new V3(0.5, 0.25, 1).Unit;

    /// <summary>
    /// The sides of a solid whose face, <paramref name="outline"/>, lies in the plane and that runs back from it by
    /// <paramref name="through"/>: one shape, shaded across the way back by how far each part of the outline faces the
    /// light, so flat sides stay flat and corners turn softly. <paramref name="window"/> is cut out of it. With no
    /// <paramref name="group"/> it is drawn straight onto the scene: a tall solid's sides reach so far in the plane's
    /// own space that their bounds would spill out of the window.
    /// </summary>
    private void Sides(Canvas? group, Plane plane, double scale, List<P2> outline, P2 through, Color light, Color dark, List<P2>? window = null)
    {
        P2 Drawn(P2 point)
        {
            if (group is not null) return point;
            var on = OnScreen(plane, scale, point);
            return new P2(on.X, on.Y);
        }

        var solid = outline.Concat(outline.Select(point => point + through)).ToList();
        foreach (var point in solid) Extend(OnScreen(plane, scale, point));

        var hull = ConvexHull(solid.Select(Drawn).ToList());
        var back = Drawn(through) - Drawn(new P2(0, 0));
        var across = new P2(-back.Y, back.X).Unit;
        var edges = VisibleEdges(outline, through);
        var stops = new List<(double At, double Lit)>();
        for (var i = 0; i < edges.Count; i++)
        {
            // A flat side keeps its shade up to its ends; the short steps of a corner blend into one turn. The corners
            // can differ in size, so each edge goes by the ones next to it.
            var (a, b, normal, length) = edges[i];
            var step = Math.Min(length, Math.Min(edges[(i + 1) % edges.Count].Length, edges[(i + edges.Count - 1) % edges.Count].Length)) / 2;
            var lit = ((plane.U * normal.X) + (plane.V * normal.Y)).Unit.Dot(Light);
            var ease = (b - a) * (step / length);
            stops.Add((Drawn(a + ease).Dot(across), lit));
            stops.Add((Drawn(b - ease).Dot(across), lit));
        }

        var (from, to) = (stops.Min(stop => stop.At), stops.Max(stop => stop.At));
        var (low, high) = (stops.Min(stop => stop.Lit), stops.Max(stop => stop.Lit));

        // An absolute brush counts from the corner of the shape's bounds, not from where its markup counts.
        var corner = new P2(hull.Min(point => point.X), hull.Min(point => point.Y));
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = ((across * from) - corner).ToPoint(),
            EndPoint = ((across * to) - corner).ToPoint(),
        };
        foreach (var (at, lit) in stops.OrderBy(stop => stop.At))
        {
            // Squared, to hold the two flat sides of a box well apart.
            var t = high - low < 0.01 ? 0.5 : (lit - low) / (high - low);
            brush.GradientStops.Add(new GradientStop { Color = Mix(dark, light, t * t), Offset = (at - from) / (to - from) });
        }

        var data = Polygon(hull.Select(point => point.ToPoint()).ToList());

        // Path markup fills even-odd, so a second outline cuts a window out.
        if (window is not null) data += Polygon(window.Select(point => Drawn(point).ToPoint()).ToList());
        (group ?? _scene).Children.Add(Shape(data, brush, null, 0));
    }

    /// <summary>The edges of an outline whose sides show when the solid runs back by <paramref name="through"/>.</summary>
    private static List<(P2 A, P2 B, P2 Normal, double Length)> VisibleEdges(List<P2> outline, P2 through)
    {
        var center = new P2(outline.Average(point => point.X), outline.Average(point => point.Y));
        var edges = new List<(P2, P2, P2, double)>();
        for (var i = 0; i < outline.Count; i++)
        {
            var (a, b) = (outline[i], outline[(i + 1) % outline.Count]);
            var edge = b - a;
            if (edge.Length < 0.001) continue;
            var normal = new P2(edge.Y, -edge.X).Unit;
            if (normal.Dot(((a + b) * 0.5) - center) < 0) normal *= -1;
            if (normal.Dot(through) > 0.001) edges.Add((a, b, normal, edge.Length));
        }

        return edges;
    }

    /// <summary>A fine groove round a solid's visible sides, <paramref name="depth"/> back from its face.</summary>
    private void Seam(Canvas group, List<P2> outline, P2 depth)
    {
        var across = new P2(-depth.Y, depth.X).Unit;
        var points = VisibleEdges(outline, depth).SelectMany(edge => new[] { edge.A, edge.B }).OrderBy(point => point.Dot(across)).ToList();
        if (points.Count < 2) return;

        // Short of both ends, where the line turns to follow the edge of the sides and would stick out past them.
        var (from, to) = (points[0].Dot(across) + 0.6, points[^1].Dot(across) - 0.6);
        points = points.Where(point => point.Dot(across) > from && point.Dot(across) < to).Select(point => point + depth).ToList();
        if (points.Count < 2) return;

        var data = new StringBuilder();
        for (var i = 0; i < points.Count; i++) data.Append(i == 0 ? 'M' : 'L').Append(N(points[i].X)).Append(',').Append(N(points[i].Y)).Append(' ');
        group.Children.Add(Shape(data.ToString(), null, new SolidColorBrush(_palette.Occlusion) { Opacity = 0.45 }, 1));
    }

    private static Color Mix(Color from, Color to, double t) => Color.FromArgb(
        255,
        (byte)(from.R + ((to.R - from.R) * t)),
        (byte)(from.G + ((to.G - from.G) * t)),
        (byte)(from.B + ((to.B - from.B) * t)));

    private static Color Darker(Color color, double k) => Mix(Colors.Black, color, k);

    /// <summary>
    /// A part standing <paramref name="height"/> mm proud of a surface: its sides, then its face, on a new layer.
    /// </summary>
    private Canvas Raised(Plane surface, List<P2> outline, double height, Brush face, Color light, Color dark, Brush? edge = null)
    {
        var plane = surface with { Origin = surface.Origin + (Normal(surface) * height) };
        var group = OnPlane(plane, 1);
        Sides(group, plane, 1, outline, Recede(plane, 1) * height, light, dark);
        group.Children.Add(Shape(Outline(outline), face, edge, edge is null ? 0 : 0.8));
        return group;
    }

    /// <summary>A rounded box standing on a surface.</summary>
    private Canvas RaisedRect(Plane surface, double x0, double y0, double x1, double y1, double r, double height, Brush face, Color light, Color dark, Brush? edge = null) =>
        Raised(surface, RoundedOutline(x0, y0, x1, y1, r, 6), height, face, light, dark, edge);

    /// <summary>The lit edge of a rounded face, all of it within the face so it doesn't stick out past the sides.</summary>
    private Path Rim(double width, double height, double round, double weight)
    {
        var inset = weight / 2;
        return Shape(RoundedRectPath(inset, inset, width - inset, height - inset, round - inset), null, _palette.Highlight, weight);
    }

    /// <summary>A shallow recess in a face: its floor, in the shadow of its upper edge, and a lit lower one.</summary>
    private void Inset(Plane plane, double u0, double v0, double u1, double v1, double r)
    {
        var group = OnPlane(plane, 1);
        var lip = Shape(RoundedRectPath(u0, v0, u1, v1, r), null, _palette.Highlight, 1.6);
        lip.Opacity = 0.6;
        Place(lip, new P2(0.8, 0.8));
        group.Children.Add(lip);
        group.Children.Add(Shape(RoundedRectPath(u0, v0, u1, v1, r), _palette.Recess, null, 0));
    }

    /// <summary>A punched mesh over part of a face: staggered rows of round holes.</summary>
    private void Holes(Plane plane, double u0, double u1, double v0, double v1)
    {
        const double pitch = 9, r = 2.9, row = pitch * Cos30;
        var data = new StringBuilder();

        // As many as fit, in the middle of the face; every other row is one hole shorter, so both ends match.
        var columns = (int)((u1 - u0 - (2 * r)) / pitch) + 1;
        var rows = (int)((v1 - v0 - (2 * r)) / row) + 1;
        var (left, first) = ((u0 + u1 - ((columns - 1) * pitch)) / 2, (v0 + v1 - ((rows - 1) * row)) / 2);
        for (var i = 0; i < rows; i++)
        {
            var odd = i % 2;
            for (var j = 0; j < columns - odd; j++) data.Append(Circle(left + ((j + (odd * 0.5)) * pitch), first + (i * row), r));
        }

        OnPlane(plane, 1).Children.Add(Shape(data.ToString(), _palette.Mesh, null, 0));
    }

    /// <summary>
    /// A shadow with a soft edge: rounded rectangles laid over each other from just inside the shape that throws it out
    /// to <paramref name="spread"/> past it. WinUI's own shadows don't follow a skewed plane.
    /// </summary>
    private void SoftShadow(Canvas layer, double u0, double v0, double u1, double v1, double r, double spread, byte alpha)
    {
        var steps = IsCompact ? 6 : 36;
        var limit = Math.Min(u1 - u0, v1 - v0) / 2;
        var owed = 0.0;
        for (var i = 0; i < steps; i++)
        {
            var t = (double)i / (steps - 1);
            var grow = (spread * t * 1.35) - (spread * 0.35);
            var radius = Math.Clamp(r + grow, 1, limit + grow);

            // Each layer fainter than the last, so the edge fades out rather than ending.
            // What rounding a layer to a whole alpha loses goes to the next, and one that has none is left out.
            owed += alpha * 2.4 * Math.Pow(1 - (t * 0.95), 1.4) / steps;
            var whole = Math.Round(owed);
            if (whole < 1) continue;
            owed -= whole;
            var shade = Color.FromArgb((byte)Math.Min(255, whole), 0, 0, 0);
            layer.Children.Add(Shape(RoundedRectPath(u0 - grow, v0 - grow, u1 + grow, v1 + grow, radius), Brush(shade), null, 0));
        }
    }

    /// <summary>Where one mm back along the plane's normal lands, in the plane's own units.</summary>
    private static P2 Recede(Plane plane, double scale)
    {
        var u = Direction(plane.U);
        var v = Direction(plane.V);
        var s = Direction(Normal(plane) * -1);
        var det = (u.X * v.Y) - (v.X * u.Y);
        return new P2(((s.X * v.Y) - (v.X * s.Y)) / det / scale, ((u.X * s.Y) - (s.X * u.Y)) / det / scale);
    }

    /// <summary>The plane's normal, facing the viewer.</summary>
    private static V3 Normal(Plane plane)
    {
        var n = plane.U.Cross(plane.V).Unit;
        return n.Dot(new V3(1, 1, 2 * Rise)) < 0 ? n * -1 : n;
    }

    private static Point OnScreen(Plane plane, double scale, P2 point)
    {
        var origin = Project(plane.Origin);
        var u = Direction(plane.U);
        var v = Direction(plane.V);
        return new Point(origin.X + (((u.X * point.X) + (v.X * point.Y)) * scale), origin.Y + (((u.Y * point.X) + (v.Y * point.Y)) * scale));
    }

    private static void Place(UIElement element, P2 offset)
    {
        Canvas.SetLeft(element, offset.X);
        Canvas.SetTop(element, offset.Y);
    }

    /// <summary>
    /// What of a circle shows through a same-sized circle <paramref name="offset"/> from it: the lens where they
    /// overlap, as path markup, or null when they don't.
    /// </summary>
    private static string? Lens(double r, P2 offset)
    {
        var d = offset.Length;
        if (d >= 2 * r) return null;
        if (d < 0.01) return Circle(0, 0, r);

        var mid = offset * 0.5;
        var across = new P2(-offset.Y, offset.X).Unit * Math.Sqrt((r * r) - (d * d / 4));
        var (a, b) = (mid + across, mid - across);

        // Both arcs are the short way round; which way that is depends on the side the offset lies.
        static int Sweep(P2 from, P2 to, P2 center) => (((from.X - center.X) * (to.Y - center.Y)) - ((from.Y - center.Y) * (to.X - center.X))) > 0 ? 1 : 0;
        var origin = new P2(0, 0);
        return $"M{N(a.X)},{N(a.Y)} A{N(r)},{N(r)} 0 0 {Sweep(a, b, origin)} {N(b.X)},{N(b.Y)} " +
            $"A{N(r)},{N(r)} 0 0 {Sweep(b, a, offset)} {N(a.X)},{N(a.Y)} Z";
    }

    private static List<P2> CircleOutline(P2 center, double r, int steps) =>
        Enumerable.Range(0, steps).Select(i => center + (new P2(Math.Cos(2 * Math.PI * i / steps), Math.Sin(2 * Math.PI * i / steps)) * r)).ToList();

    // ---- Motion ----------------------------------------------------------------------------------------------------

    /// <summary>Smallest playback-rate change worth committing to the compositor (~15 RPM).</summary>
    private const float RateDeadband = 0.01f;

    /// <summary>Turns a fan's blades, and their shadow with them, at its live speed under one controller.</summary>
    private void Spin(ModelFan fan, params Path[] parts)
    {
        var entry = new SpinEntry(parts, fan.Rpm);
        _spinning[fan.Id] = entry;
        if (fan.Rpm > 0 && CanSpin) StartSpin(fan.Id, entry);
    }

    private static void StartSpin(string fanId, SpinEntry entry)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(entry.Parts[0]).Compositor;

        // A fixed start angle per fan, so neighbours don't turn in lockstep.
        var start = (float)(Math.Abs(fanId.GetHashCode()) % 360);
        var linear = compositor.CreateLinearEasingFunction();
        var turn = compositor.CreateScalarKeyFrameAnimation();
        turn.InsertKeyFrame(0, start, linear);
        turn.InsertKeyFrame(1, start + 360, linear);
        turn.Duration = TimeSpan.FromSeconds(1);
        turn.IterationBehavior = AnimationIterationBehavior.Forever;
        var controller = compositor.CreateAnimationController();
        foreach (var part in entry.Parts)
        {
            var visual = ElementCompositionPreview.GetElementVisual(part);
            visual.CenterPoint = Vector3.Zero;
            visual.StartAnimation(RotationProperty, turn, controller);
        }

        var rate = Rate(entry.Rpm);
        controller.PlaybackRate = rate;
        entry.Controller = controller;
        entry.PlaybackRate = rate;
    }

    private static void StopSpin(SpinEntry entry)
    {
        if (entry.Controller is null) return;
        foreach (var part in entry.Parts) ElementCompositionPreview.GetElementVisual(part).StopAnimation(RotationProperty);
        entry.Controller = null;
        entry.PlaybackRate = -1f;
    }

    private void UpdateSpins()
    {
        if (_spinning.Count == 0) return;

        var active = CanSpin;
        foreach (var (fanId, entry) in _spinning)
        {
            if (active && entry.Rpm > 0)
            {
                if (entry.Controller is null) StartSpin(fanId, entry);
            }
            else
            {
                StopSpin(entry);
            }
        }
    }

    private void Retime(ModelFan fan)
    {
        if (!_spinning.TryGetValue(fan.Id, out var entry)) return;

        entry.Rpm = fan.Rpm;
        if (!CanSpin || fan.Rpm <= 0)
        {
            StopSpin(entry);
            return;
        }

        if (entry.Controller is null)
        {
            StartSpin(fan.Id, entry);
            return;
        }

        var rate = Rate(fan.Rpm);
        if (MathF.Abs(rate - entry.PlaybackRate) >= RateDeadband)
        {
            entry.Controller.PlaybackRate = rate;
            entry.PlaybackRate = rate;
        }
    }

    private static float Rate(double rpm) => (float)Math.Clamp(rpm * TurnsPerSecondPerRpm, 0.15, 2);

    private void StopSpins()
    {
        foreach (var entry in _spinning.Values) StopSpin(entry);
        _spinning.Clear();
    }

    /// <summary>The model rises into place when the machine kind changes.</summary>
    private void RiseIn()
    {
        if (!Motion.IsEnabled || !IsLoaded) return;

        var visual = ElementCompositionPreview.GetElementVisual(_viewbox);
        var compositor = visual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(_viewbox, true);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, Motion.EaseOut(compositor));
        fade.Duration = TimeSpan.FromMilliseconds(420);

        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.InsertKeyFrame(0, new Vector3(0, 14, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, Motion.EaseOut(compositor));
        rise.Duration = TimeSpan.FromMilliseconds(520);

        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", rise);
    }

    private void FadeIn(string fanId)
    {
        if (!Motion.IsEnabled) return;

        foreach (var child in _scene.Children)
        {
            if (child is not Canvas { Tag: string id } group || id != fanId) continue;

            var visual = ElementCompositionPreview.GetElementVisual(group);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, Motion.EaseOut(visual.Compositor));
            fade.Duration = TimeSpan.FromMilliseconds(360);
            visual.StartAnimation("Opacity", fade);
        }
    }

    // ---- Drawing primitives ----------------------------------------------------------------------------------------

    private readonly record struct V3(double X, double Y, double Z)
    {
        public double Length => Math.Sqrt(Dot(this));

        public V3 Unit => this * (1 / Length);

        public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static V3 operator *(V3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);

        public double Dot(V3 other) => (X * other.X) + (Y * other.Y) + (Z * other.Z);

        public V3 Cross(V3 other) => new((Y * other.Z) - (Z * other.Y), (Z * other.X) - (X * other.Z), (X * other.Y) - (Y * other.X));
    }

    /// <summary>A point or step in a plane's own 2D space.</summary>
    private readonly record struct P2(double X, double Y)
    {
        public double Length => Math.Sqrt((X * X) + (Y * Y));

        public P2 Unit => Length > 0 ? this * (1 / Length) : this;

        public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);

        public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);

        public static P2 operator *(P2 a, double k) => new(a.X * k, a.Y * k);

        public double Dot(P2 other) => (X * other.X) + (Y * other.Y);

        public Point ToPoint() => new(X, Y);
    }

    /// <summary>A flat 2D space laid on a face: (u, v) lands at Origin + u·U + v·V.</summary>
    private readonly record struct Plane(V3 Origin, V3 U, V3 V);

    private static Point Project(V3 v) => new((v.Y - v.X) * Cos30, ((v.X + v.Y) * Rise) - v.Z);

    private static Point Direction(V3 v) => new((v.Y - v.X) * Cos30, ((v.X + v.Y) * Rise) - v.Z);

    private void Extend(Point point)
    {
        _minX = Math.Min(_minX, point.X);
        _minY = Math.Min(_minY, point.Y);
        _maxX = Math.Max(_maxX, point.X);
        _maxY = Math.Max(_maxY, point.Y);
    }

    /// <summary>Widens the drawing's bounds to at least this, the drawing in the middle.</summary>
    private void Reserve(double width, double height)
    {
        var (x, y) = (Math.Max(0, width - (_maxX - _minX)) / 2, Math.Max(0, height - (_maxY - _minY)) / 2);
        (_minX, _maxX, _minY, _maxY) = (_minX - x, _maxX + x, _minY - y, _maxY + y);
    }

    private Path Face(Brush? fill, Brush? stroke, params V3[] corners)
    {
        var points = corners.Select(Project).ToList();
        foreach (var point in points) Extend(point);
        return AddShape(Polygon(points), fill, stroke, stroke is null ? 0 : 1);
    }

    /// <summary>The three faces a viewer sees of an axis-aligned box: top, left side (x max) and front (y max).</summary>
    private void Box(V3 min, V3 max, Brush top, Brush left, Brush front)
    {
        var edge = _palette.Edge;
        Face(left, edge, new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(max.X, min.Y, max.Z));
        Face(front, edge, new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z));
        Face(top, edge, new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z));
    }

    /// <summary>The shadow under a machine with a <paramref name="width"/> by <paramref name="depth"/> footprint, its corners as round.</summary>
    private void FloorShadow(double width, double depth, double round, double spread)
    {
        // The far end of the shadow is too faint to make room for.
        var reach = spread * 0.6;
        foreach (var point in RoundedOutline(-reach, -reach, width + reach, depth + reach, round + reach, 8)) Extend(Project(new V3(point.X, point.Y, 0)));
        SoftShadow(OnPlane(new Plane(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)), 1), 0, 0, width, depth, round, spread, _palette.ShadowAlpha);
    }

    /// <summary>
    /// Soft shadow where surfaces meet: a band on the plane, darkest along v = 0 and gone by <paramref name="v1"/>.
    /// </summary>
    private void Occlude(Plane plane, double u0, double u1, double v0, double v1)
    {
        var shade = _palette.Occlusion;
        var band = OnPlane(plane, 1);
        band.Children.Add(Shape(Rect(u0, v0, u1, v1), new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = shade, Offset = 0 },
                new GradientStop { Color = Color.FromArgb((byte)(shade.A / 4), shade.R, shade.G, shade.B), Offset = 0.45 },
                new GradientStop { Color = Color.FromArgb(0, shade.R, shade.G, shade.B), Offset = 1 },
            },
        }, null, 0));
    }

    /// <summary>What a glass panel reflects: a broad soft sheen and a narrow one, across it.</summary>
    private static Brush Reflection() => new LinearGradientBrush
    {
        StartPoint = new Point(0, 0),
        EndPoint = new Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.18 },
            new GradientStop { Color = Color.FromArgb(40, 255, 255, 255), Offset = 0.32 },
            new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.46 },
            new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.55 },
            new GradientStop { Color = Color.FromArgb(28, 255, 255, 255), Offset = 0.585 },
            new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.62 },
        },
    };

    private void Stroke(string data, Brush stroke, double thickness) => AddShape(data, null, stroke, thickness);

    /// <summary>
    /// A canvas whose contents are drawn in the plane's own units, mapped onto it. It doesn't widen the drawing's bounds:
    /// the solids do, and what is drawn on them stays within.
    /// </summary>
    private Canvas OnPlane(Plane plane, double scale)
    {
        var u = Direction(plane.U);
        var v = Direction(plane.V);
        var origin = Project(plane.Origin);
        var canvas = new Canvas
        {
            IsHitTestVisible = false,
            RenderTransform = new MatrixTransform
            {
                Matrix = new Microsoft.UI.Xaml.Media.Matrix(u.X * scale, u.Y * scale, v.X * scale, v.Y * scale, origin.X, origin.Y),
            },
        };

        _scene.Children.Add(canvas);
        return canvas;
    }

    private Path AddShape(string data, Brush? fill, Brush? stroke, double thickness)
    {
        var shape = Shape(data, fill, stroke, thickness);
        _scene.Children.Add(shape);
        return shape;
    }

    private static Path Shape(string data, Brush? fill, Brush? stroke, double thickness) => new()
    {
        Data = DotMatrix.Parse(data),
        Fill = fill,
        Stroke = stroke,
        StrokeThickness = thickness,
        StrokeLineJoin = PenLineJoin.Round,
        IsHitTestVisible = false,
    };

    private static Brush Brush(Color color) => new SolidColorBrush(color);

    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Polygon(IReadOnlyList<Point> points)
    {
        var data = new StringBuilder("M");
        for (var i = 0; i < points.Count; i++) data.Append(i == 0 ? "" : " L").Append(N(points[i].X)).Append(',').Append(N(points[i].Y));
        return data.Append(" Z ").ToString();
    }

    private static string Outline(List<P2> points) => Polygon(points.Select(point => point.ToPoint()).ToList());

    private static string Line(V3 a, V3 b)
    {
        var (p, q) = (Project(a), Project(b));
        return $"M{N(p.X)},{N(p.Y)} L{N(q.X)},{N(q.Y)} ";
    }

    private static string Rect(double x0, double y0, double x1, double y1, double radius = 0) =>
        radius > 0 ? RoundedRectPath(x0, y0, x1, y1, radius) : $"M{N(x0)},{N(y0)} H{N(x1)} V{N(y1)} H{N(x0)} Z ";

    private static string RoundedRectPath(double x0, double y0, double x1, double y1, double r) =>
        $"M{N(x0 + r)},{N(y0)} H{N(x1 - r)} A{N(r)},{N(r)} 0 0 1 {N(x1)},{N(y0 + r)} V{N(y1 - r)} " +
        $"A{N(r)},{N(r)} 0 0 1 {N(x1 - r)},{N(y1)} H{N(x0 + r)} A{N(r)},{N(r)} 0 0 1 {N(x0)},{N(y1 - r)} " +
        $"V{N(y0 + r)} A{N(r)},{N(r)} 0 0 1 {N(x0 + r)},{N(y0)} Z ";

    private static string Circle(double x, double y, double r) =>
        $"M{N(x - r)},{N(y)} A{N(r)},{N(r)} 0 1 0 {N(x + r)},{N(y)} A{N(r)},{N(r)} 0 1 0 {N(x - r)},{N(y)} Z ";

    /// <summary>
    /// Points round a rounded rectangle, for hulls. The corners at <paramref name="y0"/> can have a
    /// <paramref name="farRadius"/> of their own.
    /// </summary>
    private static List<P2> RoundedOutline(double x0, double y0, double x1, double y1, double radius, int stepsPerCorner, double? farRadius = null)
    {
        var points = new List<P2>();
        var far = farRadius ?? radius;
        var corners = new[] { (x1 - radius, y1 - radius, radius, 0.0), (x0 + radius, y1 - radius, radius, 90.0), (x0 + far, y0 + far, far, 180.0), (x1 - far, y0 + far, far, 270.0) };
        foreach (var (cx, cy, r, start) in corners)
        {
            for (var i = 0; i <= stepsPerCorner; i++)
            {
                var angle = (start + (90.0 * i / stepsPerCorner)) * Math.PI / 180;
                points.Add(new P2(cx + (r * Math.Cos(angle)), cy + (r * Math.Sin(angle))));
            }
        }

        return points;
    }

    /// <summary>Convex hull (monotone chain).</summary>
    private static List<P2> ConvexHull(List<P2> points)
    {
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        static double Cross(P2 o, P2 a, P2 b) => ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));

        var hull = new List<P2>();
        foreach (var pass in new[] { points, Enumerable.Reverse(points).ToList() })
        {
            var start = hull.Count;
            foreach (var point in pass)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], point) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(point);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    // ---- Materials -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The icon's two materials: graphite (the black icon) on light surfaces, pale aluminium (the white icon) on dark
    /// ones. Top faces are lightest, the left side next and the front darkest, as if lit from above left.
    /// </summary>
    private sealed record Palette(
        Brush Top, Brush Left, Brush Right, Brush Edge,
        Brush Floor, Brush Wall, Brush Tray, Brush Board, Brush BoardEdge, Brush Ram, Brush RamSide,
        Brush Heatsink, Brush HeatsinkSide, Brush HeatsinkFront, Brush Fin,
        Brush Shroud, Color ShroudLight, Color ShroudDark,
        Brush Glass, double GlassOpacity, Brush Recess, Brush Mesh, Brush Button, Brush Screen, double ScreenOpacity, Brush Key, Brush KeyCap, Brush KeySide, Brush KeyWell, Brush Foot, Color FootLight,
        Brush FanFrame, Brush FanEdge, Brush Throat, Color BladeTip, Color BladeRoot, Brush Hub, Brush HubCenter,
        Color FanSideLight, Color FanSideDark, Brush Screw, Color WallDeep, Color WallLit, Color FloorLit, Color FloorDeep,
        Brush BladeShadow, Color HubSideLight, Color HubSideDark, Brush HubCap,
        Color PartLight, Color PartDark, Brush PartShade, Brush Highlight, Color Occlusion,
        Color ShellLight, Color ShellDark, Color LidLight, Color LidDark,
        byte ShadowAlpha, byte CastAlpha)
    {
        /// <summary>True for the pale aluminium, the material of the dark theme.</summary>
        public bool IsLight => ReferenceEquals(this, Aluminium);

        /// <summary>The accent on the machine's shell.</summary>
        public Color Accent => AccentOn(darkSurface: !IsLight);

        /// <summary>
        /// The accent on a picked fan, whose pale or dark frame and dark throat carry it side by side: on aluminium the
        /// accent itself, which holds against both.
        /// </summary>
        public Color FanAccent => IsLight && Application.Current.Resources["SystemAccentColor"] is Color color ? color : AccentOn(darkSurface: true);

        /// <summary>The light shade of the accent reads on a dark surface, the dark shade on a light one.</summary>
        public Color AccentOn(bool darkSurface) =>
            Application.Current.Resources[darkSurface ? "SystemAccentColorLight2" : "SystemAccentColorDark1"] is Color color ? color : Colors.DodgerBlue;

        public static readonly Palette Graphite = new(
            Top: Gradient("#4b4b53", "#38383f"), Left: Gradient("#2e2e34", "#232328"), Right: Gradient("#1d1d21", "#151518"), Edge: Solid("#5c5c64", 0.6),
            Floor: Solid("#101013"), Wall: Solid("#0b0b0d"), Tray: Solid("#141417"), Board: Solid("#1e1e23"), BoardEdge: Solid("#2e2e35"),
            Ram: Solid("#55555d"), RamSide: Solid("#2a2a30"),
            Heatsink: Solid("#6a6a72"), HeatsinkSide: Solid("#4a4a52"), HeatsinkFront: Solid("#3a3a41"), Fin: Solid("#2a2a30"),
            Shroud: Gradient("#45454d", "#32323a"), ShroudLight: Parse("#34343b"), ShroudDark: Parse("#16161a"),
            Glass: Solid("#9a9aa2"), GlassOpacity: 0.10, Recess: Solid("#131316", 0.6), Mesh: Solid("#08080a"), Button: Solid("#62626a"),
            Screen: Gradient("#202026", "#0c0c0e"), ScreenOpacity: 0.4, Key: Solid("#26262b"), KeyCap: Solid("#2a2a30"), KeySide: Solid("#0e0e11"), KeyWell: Solid("#1a1a1e"), Foot: Solid("#0e0e10"), FootLight: Parse("#1d1d21"),
            FanFrame: Gradient("#3a3a41", "#212126"), FanEdge: Solid("#62626a", 0.6), Throat: Solid("#08080a"),
            BladeTip: Parse("#a2a2aa"), BladeRoot: Parse("#5c5c64"), Hub: Gradient("#7a7a82", "#4e4e55"), HubCenter: Solid("#2a2a2f"),
            FanSideLight: Parse("#4b4b52"), FanSideDark: Parse("#111114"), Screw: Solid("#45454c"),
            WallDeep: Parse("#08080a"), WallLit: Parse("#1b1b1f"), FloorLit: Parse("#34343a"), FloorDeep: Parse("#08080a"),
            BladeShadow: Solid("#08080a", 0.85), HubSideLight: Parse("#64646b"), HubSideDark: Parse("#2a2a2f"), HubCap: Solid("#9a9aa2"),
            PartLight: Parse("#4e4e56"), PartDark: Parse("#17171a"), PartShade: Solid("#2a2a30"), Highlight: Solid("#8a8a94", 0.55), Occlusion: Color.FromArgb(150, 0, 0, 0),
            ShellLight: Parse("#2e2e35"), ShellDark: Parse("#0f0f12"), LidLight: Parse("#55555e"), LidDark: Parse("#232328"),
            ShadowAlpha: 90, CastAlpha: 190);

        public static readonly Palette Aluminium = new(
            Top: Gradient("#ffffff", "#e9e9ee"), Left: Gradient("#d6d6dd", "#c2c2ca"), Right: Gradient("#b2b2bb", "#9e9ea8"), Edge: Solid("#ffffff", 0.5),
            Floor: Solid("#3a3a41"), Wall: Solid("#2b2b31"), Tray: Solid("#33333a"), Board: Solid("#46464e"), BoardEdge: Solid("#5a5a63"),
            Ram: Solid("#d6d6dd"), RamSide: Solid("#8a8a94"),
            Heatsink: Solid("#f4f4f6"), HeatsinkSide: Solid("#c4c4cc"), HeatsinkFront: Solid("#5f5f69"), Fin: Solid("#8a8a94"),
            Shroud: Gradient("#5a5a64", "#484851"), ShroudLight: Parse("#4a4a53"), ShroudDark: Parse("#222227"),
            Glass: Solid("#ffffff"), GlassOpacity: 0.09, Recess: Solid("#8a8a96", 0.22), Mesh: Solid("#6e6e79"), Button: Solid("#c4c4cc"),
            Screen: Gradient("#2a2a30", "#151518"), ScreenOpacity: 0.55, Key: Solid("#d2d2d9"), KeyCap: Solid("#55555f"), KeySide: Solid("#24242a"), KeyWell: Solid("#b4b4bd"), Foot: Solid("#3a3a41"), FootLight: Parse("#55555e"),
            FanFrame: Gradient("#f4f4f6", "#c4c4cc"), FanEdge: Solid("#ffffff", 0.8), Throat: Solid("#26262b"),
            BladeTip: Parse("#f6f6f8"), BladeRoot: Parse("#9c9ca6"), Hub: Gradient("#e3e3e8", "#b4b4bd"), HubCenter: Solid("#55555e"),
            FanSideLight: Parse("#ececf1"), FanSideDark: Parse("#83838e"), Screw: Solid("#d2d2d9"),
            WallDeep: Parse("#2a2a30"), WallLit: Parse("#46464e"), FloorLit: Parse("#6a6a73"), FloorDeep: Parse("#26262b"),
            BladeShadow: Solid("#1a1a1e", 0.7), HubSideLight: Parse("#f4f4f6"), HubSideDark: Parse("#a2a2ac"), HubCap: Solid("#ffffff"),
            PartLight: Parse("#d6d6dd"), PartDark: Parse("#7c7c87"), PartShade: Solid("#8a8a94"), Highlight: Solid("#ffffff", 0.9), Occlusion: Color.FromArgb(140, 0, 0, 0),
            ShellLight: Parse("#d4d4db"), ShellDark: Parse("#8e8e99"), LidLight: Parse("#f4f4f7"), LidDark: Parse("#a8a8b2"),
            ShadowAlpha: 190, CastAlpha: 130);

        private static Color Parse(string hex) => Color.FromArgb(
            255,
            byte.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber),
            byte.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber),
            byte.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber));

        private static Brush Solid(string hex, double opacity = 1) => new SolidColorBrush(Parse(hex)) { Opacity = opacity };

        private static Brush Gradient(string from, string to) => new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Parse(from), Offset = 0 },
                new GradientStop { Color = Parse(to), Offset = 1 },
            },
        };
    }
}
