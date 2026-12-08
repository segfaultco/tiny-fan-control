using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace FanControl.WinUI3.Controls;

/// <summary>Many little squares as one path, for a dot matrix small enough not to need a bitmap.</summary>
internal static class DotMatrix
{
    public static void AddCell(StringBuilder data, double left, double top, double size) =>
        data.Append(CultureInfo.InvariantCulture, $"M{left},{top}h{size}v{size}h-{size}z");

    public static Geometry? Parse(StringBuilder data) =>
        data.Length == 0 ? null : (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data.ToString());
}
