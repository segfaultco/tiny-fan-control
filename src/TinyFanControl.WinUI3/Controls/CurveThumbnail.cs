using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// A small, read-only picture of a curve in the editor's dot-matrix style: columns of cells from 0 to 100 °C, lit up
/// to the speed the curve gives there. The column at <see cref="NowTemperatureC"/> is picked out, as on the chart.
/// </summary>
/// <remarks>Drawn with <see cref="DotMatrixLayers"/>: six Paths however many cells it has.</remarks>
public sealed partial class CurveThumbnail : UserControl
{
    private const int Columns = 20;
    private const int Rows = 8;
    private const double Pitch = 4;
    private const double Cell = 3;

    private readonly DotMatrixLayers _cells = new(liftNowOff: false);

    /// <summary>The column last drawn as now, or -1 for none.</summary>
    private int _nowColumn = -1;

    public CurveThumbnail()
    {
        Width = (Columns * Pitch) - (Pitch - Cell);
        Height = (Rows * Pitch) - (Pitch - Cell);
        IsTabStop = false;
        IsHitTestVisible = false;
        Content = _cells.Surface;
    }

    /// <remarks>Kept as a CLR property so <c>{x:Bind}</c> does not marshal managed arrays across the WinRT ABI.</remarks>
    public IReadOnlyList<CurvePoint>? Points
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Draw();
        }
    }

    /// <summary>The current reading, or NaN for none.</summary>
    public double NowTemperatureC
    {
        get;
        set
        {
            field = value;

            // A live reading changes by fractions of a degree; the picture only when it moves into another column.
            var column = double.IsNaN(value) ? -1 : Math.Clamp((int)(value / CurveMath.MaxTemperatureC * Columns), 0, Columns - 1);
            if (column == _nowColumn) return;

            _nowColumn = column;
            Draw();
        }
    } = double.NaN;

    private void Draw()
    {
        var points = Points;

        for (var column = 0; column < Columns; column++)
        {
            // As on the chart, each column shows the curve at the temperature in its middle.
            var temperature = (column + 0.5) / Columns * CurveMath.MaxTemperatureC;
            var percentage = points is { Count: > 0 } ? CurveMath.Evaluate(points, temperature) : 0;
            var lit = (int)Math.Round(percentage / 100 * Rows);
            _cells.AddColumn(column * Pitch, Rows, lit, isNow: column == _nowColumn, Pitch, Cell);
        }

        _cells.Commit();
    }
}
