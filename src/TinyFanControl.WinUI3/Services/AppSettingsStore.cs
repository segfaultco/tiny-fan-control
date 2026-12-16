using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.Services;

/// <param name="Theme">Default follows Windows.</param>
/// <param name="CloseToTray">Closing the window keeps the app in the tray; otherwise closing it exits the app.</param>
public sealed record AppSettings(
    ElementTheme Theme = ElementTheme.Default,
    TemperatureUnit TemperatureUnit = TemperatureUnit.Celsius,
    bool CloseToTray = true);

/// <summary>
/// Keeps how the app looks and closes (%LocalAppData%\TinyFanControl\settings.json). The service never sees it. A missing file means
/// the defaults.
/// </summary>
public sealed class AppSettingsStore
{
    private readonly string? _path;

    private AppSettingsStore(string? path) => _path = path;

    /// <summary>The store a real launch uses.</summary>
    public static AppSettingsStore ForCurrentUser() => new(Path.Combine(AppDataFolder.Get(), "settings.json"));

    /// <summary>For <c>--demo</c>: starts from the defaults and never touches the disk.</summary>
    public static AppSettingsStore InMemory() => new(null);

    /// <summary>The saved settings; the default for anything missing or unreadable.</summary>
    public AppSettings Load()
    {
        if (_path is null) return new AppSettings();

        try
        {
            if (!File.Exists(_path)) return new AppSettings();

            using var stream = File.OpenRead(_path);
            var stored = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.StoredSettings);
            return new AppSettings(
                Parse<ElementTheme>(stored?.Theme),
                Parse<TemperatureUnit>(stored?.TemperatureUnit),
                stored?.CloseToTray ?? true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Saves the settings. Throws when the file can't be written.</summary>
    public void Save(AppSettings settings)
    {
        if (_path is null) return;

        var stored = new StoredSettings
        {
            Theme = settings.Theme.ToString(),
            TemperatureUnit = settings.TemperatureUnit.ToString(),
            CloseToTray = settings.CloseToTray,
        };

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

        // Write beside the file and swap it in, so a crash mid-write never leaves half a file behind.
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(stored, AppSettingsJsonContext.Default.StoredSettings));
        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>The named value; the first one when there is none by that name.</summary>
    private static T Parse<T>(string? name) where T : struct, Enum =>
        Enum.TryParse<T>(name, true, out var value) && Enum.IsDefined(value) ? value : default;

    internal sealed class StoredSettings
    {
        public string? Theme { get; set; }

        public string? TemperatureUnit { get; set; }

        public bool? CloseToTray { get; set; }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettingsStore.StoredSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
