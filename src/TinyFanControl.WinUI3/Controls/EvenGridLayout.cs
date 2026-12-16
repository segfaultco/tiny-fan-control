using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// As many equal columns as fit, the last one ending exactly at the right edge. UniformGridLayout rounds its columns
/// down to whole DIPs, which leaves a full row a little short of it.
/// </summary>
public sealed partial class EvenGridLayout : NonVirtualizingLayout
{
    public double MinItemWidth { get; set; } = 100;

    public double Spacing { get; set; }

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        var columns = Columns(availableSize.Width);
        var width = ItemWidth(availableSize.Width, columns);
        var height = 0.0;
        foreach (var child in context.Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        var rows = (context.Children.Count + columns - 1) / columns;
        return new Size(availableSize.Width, rows == 0 ? 0 : (rows * (height + Spacing)) - Spacing);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        var columns = Columns(finalSize.Width);
        var width = ItemWidth(finalSize.Width, columns);
        var height = 0.0;
        foreach (var child in context.Children) height = Math.Max(height, child.DesiredSize.Height);

        for (var i = 0; i < context.Children.Count; i++)
        {
            context.Children[i].Arrange(new Rect((i % columns) * (width + Spacing), (i / columns) * (height + Spacing), width, height));
        }

        return finalSize;
    }

    private int Columns(double width) => Math.Max(1, (int)((width + Spacing) / (MinItemWidth + Spacing)));

    private double ItemWidth(double width, int columns) => Math.Max(0, (width + Spacing) / columns - Spacing);
}
