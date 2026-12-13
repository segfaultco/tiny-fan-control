using System;
using System.Collections.Generic;
using System.Text;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// A small, read-only picture of a curve in the editor's dot-matrix style: columns of cells from 0 to 100 °C, lit up
/// to the speed the curve gives there. The column at <see cref="NowTemperatureC"/> is picked out, as on the chart.
/// </summary>
/// <remarks>
/// Each color is one Path made of many little squares, so a thumbnail costs five elements however many cells it has.
/// </remarks>
public sealed partial class CurveThumbnail : UserControl
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points),
        typeof(IReadOnlyList<CurvePoint>),
        typeof(CurveThumbnail),
        new PropertyMetadata(null, (d, _) => ((CurveThumbnail)d).Draw()));

    public static readonly DependencyProperty NowTemperatureCProperty = DependencyProperty.Register(
        nameof(NowTemperatureC),
        typeof(double),
        typeof(CurveThumbnail),
        new PropertyMetadata(double.NaN, (d, _) => ((CurveThumbnail)d).OnNowChanged()));

    private const int Columns = 20;
    private const int Rows = 8;
    private const double Pitch = 4;
    private const double Cell = 3;

    private readonly Path _off = new();
    private readonly Path _body = new() { Opacity = 0.55 };
    private readonly Path _cap = new();
    private readonly Path _nowBody = new() { Opacity = 0.55 };
    private readonly Path _nowCap = new();

    /// <summary>The column last drawn as now, or -1 for none.</summary>
    private int _nowColumn = -1;

    public CurveThumbnail()
    {
        Width = (Columns * Pitch) - (Pitch - Cell);
        Height = (Rows * Pitch) - (Pitch - Cell);
        IsTabStop = false;
        IsHitTestVisible = false;

        var surface = new Grid();
        foreach (var path in new[] { _off, _body, _cap, _nowBody, _nowCap }) surface.Children.Add(path);
        Content = surface;

        ApplyBrushes();
        ActualThemeChanged += (_, _) => ApplyBrushes();
        Loaded += (_, _) => ApplyBrushes();
    }

    public IReadOnlyList<CurvePoint>? Points
    {
        get => (IReadOnlyList<CurvePoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    /// <summary>The current reading, or NaN for none.</summary>
    public double NowTemperatureC
    {
        get => (double)GetValue(NowTemperatureCProperty);
        set => SetValue(NowTemperatureCProperty, value);
    }

    // Theme resources resolved in code don't follow a theme change on their own.
    private void ApplyBrushes()
    {
        _off.Fill = Brush("DividerStrokeColorDefaultBrush");
        _body.Fill = _cap.Fill = Brush("AccentFillColorDefaultBrush");
        _nowBody.Fill = _nowCap.Fill = Brush("SystemFillColorCautionBrush");
    }

    /// <summary>The column the current reading falls in, or -1 without one.</summary>
    private int NowColumn => double.IsNaN(NowTemperatureC)
        ? -1
        : Math.Clamp((int)(NowTemperatureC / CurveMath.MaxTemperatureC * Columns), 0, Columns - 1);

    // A live reading changes by fractions of a degree; the picture only when it moves into another column.
    private void OnNowChanged()
    {
        if (NowColumn != _nowColumn) Draw();
    }

    private void Draw()
    {
        var off = new StringBuilder();
        var body = new StringBuilder();
        var cap = new StringBuilder();
        var nowBody = new StringBuilder();
        var nowCap = new StringBuilder();

        var points = Points;
        var nowColumn = _nowColumn = NowColumn;

        for (var column = 0; column < Columns; column++)
        {
            // As on the chart, each column shows the curve at the temperature in its middle.
            var temperature = (column + 0.5) / Columns * CurveMath.MaxTemperatureC;
            var percentage = points is { Count: > 0 } ? CurveMath.Evaluate(points, temperature) : 0;
            var lit = (int)Math.Round(percentage / 100 * Rows);
            var isNow = column == nowColumn;

            for (var row = 0; row < Rows; row++)
            {
                var target = row >= lit ? off : row == lit - 1 ? (isNow ? nowCap : cap) : (isNow ? nowBody : body);
                DotMatrix.AddCell(target, column * Pitch, (Rows - 1 - row) * Pitch, Cell);
            }
        }

        _off.Data = DotMatrix.Parse(off);
        _body.Data = DotMatrix.Parse(body);
        _cap.Data = DotMatrix.Parse(cap);
        _nowBody.Data = DotMatrix.Parse(nowBody);
        _nowCap.Data = DotMatrix.Parse(nowCap);
    }

    private Brush Brush(string key) => ThemeResources.Brush(this, key);
}
