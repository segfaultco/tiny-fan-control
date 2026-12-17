using System;
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyFanControl.WinUI3.Services;
using Windows.UI;
using WinRT;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>Many little squares as one path, for a dot matrix small enough not to need a bitmap.</summary>
internal static class DotMatrix
{
    public static void AddCell(StringBuilder data, double left, double top, double size) =>
        data.Append(CultureInfo.InvariantCulture, $"M{left},{top}h{size}v{size}h-{size}z");

    [DynamicWindowsRuntimeCast(typeof(Geometry))]
    public static Geometry Parse(string data) =>
        (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);

    public static Geometry? Parse(StringBuilder data) =>
        data.Length == 0 ? null : Parse(data.ToString());

    /// <summary>The color with its alpha scaled, e.g. 2 for the lifted unlit cells of the column of now.</summary>
    public static Color WithAlpha(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Min(255, Math.Round(color.A * opacity)), color.R, color.G, color.B);
}

/// <summary>
/// The cells of a small, read-only dot matrix in the curve editor's style, one Path for each look: unlit, lit, and the
/// top lit cell, each again for the column of now, which the caution color picks out. Columns are added one at a
/// time, then <see cref="Commit"/> draws them all.
/// </summary>
internal sealed class DotMatrixLayers
{
    private readonly Path _off = new();
    private readonly Path _body = new() { Opacity = 0.55 };
    private readonly Path _cap = new();
    private readonly Path _nowOff = new();
    private readonly Path _nowBody = new() { Opacity = 0.55 };
    private readonly Path _nowCap = new();

    private readonly StringBuilder _offData = new();
    private readonly StringBuilder _bodyData = new();
    private readonly StringBuilder _capData = new();
    private readonly StringBuilder _nowOffData = new();
    private readonly StringBuilder _nowBodyData = new();
    private readonly StringBuilder _nowCapData = new();

    private readonly bool _liftNowOff;

    /// <param name="liftNowOff">Whether the column of now lifts its unlit cells too, as the chart does.</param>
    public DotMatrixLayers(bool liftNowOff)
    {
        _liftNowOff = liftNowOff;
        foreach (var path in new[] { _off, _nowOff, _body, _cap, _nowBody, _nowCap }) Surface.Children.Add(path);
    }

    /// <summary>The paths, to be the owner's content.</summary>
    public Grid Surface { get; } = new();

    /// <summary>Theme resources resolved in code don't follow a theme change on their own: call on load and on every change.</summary>
    public void ApplyBrushes(FrameworkElement owner)
    {
        var idle = ThemeResources.Brush(owner, "DividerStrokeColorDefaultBrush");
        _off.Fill = idle;
        _nowOff.Fill = _liftNowOff && idle is SolidColorBrush { Color: var color } ? new SolidColorBrush(DotMatrix.WithAlpha(color, 2)) : idle;
        _body.Fill = _cap.Fill = ThemeResources.Brush(owner, "AccentFillColorDefaultBrush");
        _nowBody.Fill = _nowCap.Fill = ThemeResources.Brush(owner, "SystemFillColorCautionBrush");
    }

    /// <summary>A column of <paramref name="rows"/> cells, the bottom <paramref name="lit"/> of them lit.</summary>
    public void AddColumn(double left, int rows, int lit, bool isNow, double pitch, double cell)
    {
        for (var row = 0; row < rows; row++)
        {
            var target = row >= lit
                ? (isNow ? _nowOffData : _offData)
                : row == lit - 1 ? (isNow ? _nowCapData : _capData) : (isNow ? _nowBodyData : _bodyData);
            DotMatrix.AddCell(target, left, (rows - 1 - row) * pitch, cell);
        }
    }

    /// <summary>Draws the columns added since the last commit, in place of what was drawn.</summary>
    public void Commit()
    {
        Set(_off, _offData);
        Set(_body, _bodyData);
        Set(_cap, _capData);
        Set(_nowOff, _nowOffData);
        Set(_nowBody, _nowBodyData);
        Set(_nowCap, _nowCapData);
    }

    private static void Set(Path path, StringBuilder data)
    {
        path.Data = DotMatrix.Parse(data);
        data.Clear();
    }
}
