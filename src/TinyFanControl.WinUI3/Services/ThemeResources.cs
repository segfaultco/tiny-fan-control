using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// Theme brushes for controls that paint from code. The app's resources answer with Windows' theme, which isn't the
/// element's when the user picked another one in Settings.
/// </summary>
internal static class ThemeResources
{
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly string[] LightNames = ["Light"];
    private static readonly string[] DarkNames = ["Dark", "Default"];
    private static readonly Dictionary<(ElementTheme Theme, string Key), Brush> Cache = [];
    private static bool _cachedHighContrast;

    /// <summary>An application-level style resource by key.</summary>
    [DynamicWindowsRuntimeCast(typeof(Style))]
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>The color of a theme brush for <paramref name="element"/>'s theme, or gray when it isn't a solid fill.</summary>
    [DynamicWindowsRuntimeCast(typeof(SolidColorBrush))]
    public static Color Color(FrameworkElement element, string key) =>
        Brush(element, key) is SolidColorBrush brush ? brush.Color : Colors.Gray;

    /// <summary>The brush as <paramref name="element"/>'s theme has it. It doesn't follow later theme changes.</summary>
    [DynamicWindowsRuntimeCast(typeof(Brush))]
    public static Brush Brush(FrameworkElement element, string key)
    {
        var highContrast = Accessibility.HighContrast;
        if (highContrast != _cachedHighContrast)
        {
            Cache.Clear();
            _cachedHighContrast = highContrast;
        }

        var theme = element.ActualTheme;
        if (!highContrast && Cache.TryGetValue((theme, key), out var cached))
        {
            return cached;
        }

        var app = Application.Current;
        var appTheme = app.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;

        // High contrast overrides every theme.
        Brush result;
        if (theme != appTheme && !highContrast && Find(app.Resources, theme, key) is { } themed)
        {
            result = themed;
        }
        else
        {
            result = app.Resources.TryGetValue(key, out var value) && value is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
        }

        if (!highContrast) Cache[(theme, key)] = result;
        return result;
    }

    /// <summary>
    /// Looks in the dictionaries of one theme, WinUI's before the app's: the app's answer for some system colors they
    /// don't hold, with the app theme's. A brush found this way can still have that theme's color too, so a "…Brush"
    /// that only wraps a color of its own name is made from that color.
    /// </summary>
    [DynamicWindowsRuntimeCast(typeof(ResourceDictionary))]
    [DynamicWindowsRuntimeCast(typeof(Brush))]
    private static Brush? Find(ResourceDictionary resources, ElementTheme theme, string key)
    {
        for (var i = resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (Find(resources.MergedDictionaries[i], theme, key) is { } found) return found;
        }

        var names = theme == ElementTheme.Light ? LightNames : DarkNames;
        var colorKey = key.EndsWith("Brush", System.StringComparison.Ordinal) ? key[..^"Brush".Length] : null;
        foreach (var name in names)
        {
            if (!resources.ThemeDictionaries.TryGetValue(name, out var entry) || entry is not ResourceDictionary themed) continue;
            if (colorKey is not null && themed.TryGetValue(colorKey, out var value) && value is Color color) return new SolidColorBrush(color);
            if (themed.TryGetValue(key, out value) && value is Brush brush) return brush;
        }

        return null;
    }
}
