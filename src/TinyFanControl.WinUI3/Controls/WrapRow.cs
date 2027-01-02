using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// Lays visible children out in a horizontal row and wraps to a second line when text scaling or a long translation
/// would otherwise clip a button off the edge.
/// </summary>
public sealed partial class WrapRow : Panel
{
    public double HorizontalSpacing { get; set; } = 8;

    public double VerticalSpacing { get; set; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Flow(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Flow(finalSize.Width, arrange: true);
        return finalSize;
    }

    /// <summary>Goes through the children as they are laid out, and places them when asked.</summary>
    /// <returns>How much room they take.</returns>
    private Size Flow(double maxWidth, bool arrange)
    {
        double x = 0, y = 0, width = 0, lineHeight = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;

            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > maxWidth)
            {
                x = 0;
                y += lineHeight + VerticalSpacing;
                lineHeight = 0;
            }

            if (arrange) child.Arrange(new Rect(x, y, Math.Min(size.Width, maxWidth), size.Height));
            width = Math.Max(width, x + size.Width);
            x += size.Width + HorizontalSpacing;
            lineHeight = Math.Max(lineHeight, size.Height);
        }

        return new Size(Math.Min(width, maxWidth), y + lineHeight);
    }
}
