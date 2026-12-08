using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace FanControl.WinUI3.Services;

/// <summary>
/// Theme brushes for controls that paint from code. The app's resources answer with Windows' theme, which isn't the
/// element's when the user picked another one in Settings.
/// </summary>
internal static class ThemeResources
{
    private static readonly AccessibilitySettings Accessibility = new();

    /// <summary>The brush as <paramref name="element"/>'s theme has it. It doesn't follow later theme changes.</summary>
    public static Brush Brush(FrameworkElement element, string key)
    {
        var app = Application.Current;
        var appTheme = app.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;

        // High contrast overrides every theme.
        if (element.ActualTheme != appTheme && !Accessibility.HighContrast && Find(app.Resources, element.ActualTheme, key) is { } themed)
        {
            return themed;
        }

        return app.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
    }

    /// <summary>
    /// Looks in the dictionaries of one theme, WinUI's before the app's: the app's answer for some system colors they
    /// don't hold, with the app theme's. A brush found this way can still have that theme's color too, so a "…Brush"
    /// that only wraps a color of its own name is made from that color.
    /// </summary>
    private static Brush? Find(ResourceDictionary resources, ElementTheme theme, string key)
    {
        for (var i = resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (Find(resources.MergedDictionaries[i], theme, key) is { } found) return found;
        }

        string[] names = theme == ElementTheme.Light ? ["Light"] : ["Dark", "Default"];
        foreach (var name in names)
        {
            if (!resources.ThemeDictionaries.TryGetValue(name, out var entry) || entry is not ResourceDictionary themed) continue;
            if (themed.TryGetValue(key[..^"Brush".Length], out var value) && value is Color color) return new SolidColorBrush(color);
            if (themed.TryGetValue(key, out value) && value is Brush brush) return brush;
        }

        return null;
    }
}
