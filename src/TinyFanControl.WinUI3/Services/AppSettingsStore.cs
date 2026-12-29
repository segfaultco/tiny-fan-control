using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using TinyFanControl.Storage;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.Services;

/// <param name="Theme">Default follows Windows.</param>
/// <param name="KeepInTray">
/// The app starts in the tray at sign-in, and closing the window keeps it there; otherwise it doesn't start by itself, and
/// closing the window exits it.
/// </param>
public sealed record AppSettings(
    ElementTheme Theme = ElementTheme.Default,
    TemperatureUnit TemperatureUnit = TemperatureUnit.Celsius,
    bool KeepInTray = true);

/// <summary>
/// Keeps how the app looks, starts and closes (%LocalAppData%\TinyFanControl\settings.json). The service never sees it.
/// A missing file means the defaults.
/// </summary>
public sealed class AppSettingsStore
{
    private readonly string? _path;

    private AppSettingsStore(string? path) => _path = path;

    /// <summary>The store a real launch uses.</summary>
    public static AppSettingsStore ForCurrentUser() => new(Path.Combine(AppDataFolder.Get(), "settings.json"));

    /// <summary>For <c>--demo</c>: starts from the defaults and never touches the disk.</summary>
    public static AppSettingsStore InMemory() => new(null);

    /// <summary>The saved settings; the default for anything missing or malformed. Throws when the file can't be opened.</summary>
    public AppSettings Rehydrate()
    {
        if (_path is null || StoreFile.Read(_path, AppStoreContext.Default.StoredSettings) is not StoredSettings stored)
            return new AppSettings();

        return new AppSettings(
            Parse<ElementTheme>(stored.Theme),
            Parse<TemperatureUnit>(stored.TemperatureUnit),
            stored.CloseToTray ?? true);
    }

    /// <summary>Saves the settings. Throws when the file can't be written.</summary>
    public Task PersistAsync(AppSettings settings)
    {
        if (_path is null) return Task.CompletedTask;

        var stored = new StoredSettings
        {
            Theme = settings.Theme.ToString(),
            TemperatureUnit = settings.TemperatureUnit.ToString(),
            CloseToTray = settings.KeepInTray,
        };

        return StoreFile.WriteAsync(_path, stored, AppStoreContext.Default.StoredSettings);
    }

    /// <summary>The named value; the first one when there is none by that name.</summary>
    private static T Parse<T>(string? name) where T : struct, Enum =>
        Enum.TryParse<T>(name, true, out var value) && Enum.IsDefined(value) ? value : default;

    internal sealed class StoredSettings
    {
        public string? Theme { get; set; }

        public string? TemperatureUnit { get; set; }

        /// <summary><see cref="AppSettings.KeepInTray"/>, under the name 0.1.0 saved it with.</summary>
        public bool? CloseToTray { get; set; }
    }
}
