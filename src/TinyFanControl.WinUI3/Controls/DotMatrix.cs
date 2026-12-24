using System;
using System.Globalization;
using System.Text;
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
    /// <summary>
    /// Adds a column of <paramref name="rows"/> cells, the bottom <paramref name="lit"/> of them lit. As on the chart, the
    /// top lit cell looks different from those under it, so each look has a path of its own.
    /// </summary>
    public static void AddColumn(StringBuilder off, StringBuilder body, StringBuilder cap, double left, double top, int rows, int lit, double pitch, double cell)
    {
        for (var row = 0; row < rows; row++)
        {
            var target = row >= lit ? off : row == lit - 1 ? cap : body;
            target.Append(CultureInfo.InvariantCulture, $"M{left},{top + ((rows - 1 - row) * pitch)}h{cell}v{cell}h-{cell}z");
        }
    }

    /// <summary>Draws the cells added to <paramref name="data"/>, in place of what was drawn, and empties it for the next ones.</summary>
    public static void Draw(Path path, StringBuilder data)
    {
        path.Data = data.Length == 0 ? null : Parse(data.ToString());
        data.Clear();
    }

    [DynamicWindowsRuntimeCast(typeof(Geometry))]
    public static Geometry Parse(string data) =>
        (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);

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
        Surface = new Grid { Children = { _off, _nowOff, _body, _cap, _nowBody, _nowCap } };

        // Theme resources resolved in code don't follow a theme change on their own.
        ApplyBrushes();
        Surface.ActualThemeChanged += (_, _) => ApplyBrushes();
        Surface.Loaded += (_, _) => ApplyBrushes();
    }

    /// <summary>The paths, to be the owner's content.</summary>
    public Grid Surface { get; }

    private void ApplyBrushes()
    {
        var idle = ThemeResources.Brush(Surface, "DividerStrokeColorDefaultBrush");
        _off.Fill = idle;
        _nowOff.Fill = _liftNowOff && idle is SolidColorBrush { Color: var color } ? new SolidColorBrush(DotMatrix.WithAlpha(color, 2)) : idle;
        _body.Fill = _cap.Fill = ThemeResources.Brush(Surface, "AccentFillColorDefaultBrush");
        _nowBody.Fill = _nowCap.Fill = ThemeResources.Brush(Surface, "SystemFillColorCautionBrush");
    }

    /// <summary>A column of <paramref name="rows"/> cells, the bottom <paramref name="lit"/> of them lit.</summary>
    public void AddColumn(double left, int rows, int lit, bool isNow, double pitch, double cell)
    {
        var (off, body, cap) = isNow ? (_nowOffData, _nowBodyData, _nowCapData) : (_offData, _bodyData, _capData);
        DotMatrix.AddColumn(off, body, cap, left, top: 0, rows, lit, pitch, cell);
    }

    /// <summary>Draws the columns added since the last commit, in place of what was drawn.</summary>
    public void Commit()
    {
        DotMatrix.Draw(_off, _offData);
        DotMatrix.Draw(_body, _bodyData);
        DotMatrix.Draw(_cap, _capData);
        DotMatrix.Draw(_nowOff, _nowOffData);
        DotMatrix.Draw(_nowBody, _nowBodyData);
        DotMatrix.Draw(_nowCap, _nowCapData);
    }
}
