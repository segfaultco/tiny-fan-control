using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// What the Settings dialog changes. A change takes effect and is saved at once. The main view model keeps the one
/// instance, as the settings apply with the dialog closed.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsStore _store;
    private readonly bool _loaded;

    /// <summary>Why the saved settings couldn't be read, or null. Nothing is saved then: it would replace them.</summary>
    private readonly string? _readError;

    /// <summary>Whether something changed since the last save began.</summary>
    private bool _unsaved;

    public SettingsViewModel(AppSettingsStore store)
    {
        _store = store;
        AppSettings saved;
        try
        {
            saved = store.Rehydrate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            saved = new AppSettings();
            _readError = $"Your saved settings couldn't be read when the app started, and are left as they were. Restart the app to change them. {ex.Message}";
        }

        (Theme, TemperatureUnit, CloseToTray) = saved;
        _loaded = true;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeIndex))]
    public partial ElementTheme Theme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemperatureUnitIndex))]
    public partial TemperatureUnit TemperatureUnit { get; set; }

    /// <summary>Closing the window keeps the app in the tray. Off, closing it exits the app; the service runs on.</summary>
    [ObservableProperty]
    public partial bool CloseToTray { get; set; }

    /// <summary>Why the last change couldn't be saved, or null. It is in effect all the same, until the app exits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    public partial string? SaveError { get; private set; }

    public bool HasSaveError => SaveError is not null;

    /// <summary>Completes once every change so far is saved, or couldn't be. Never fails.</summary>
    public Task Saving { get; private set; } = Task.CompletedTask;

    // For the pickers, which list the values in their order. They report -1 while they load.

    public int ThemeIndex
    {
        get => (int)Theme;
        set
        {
            if (value >= 0) Theme = (ElementTheme)value;
        }
    }

    public int TemperatureUnitIndex
    {
        get => (int)TemperatureUnit;
        set
        {
            if (value >= 0) TemperatureUnit = (TemperatureUnit)value;
        }
    }

    partial void OnThemeChanged(ElementTheme value) => Save();

    partial void OnTemperatureUnitChanged(TemperatureUnit value)
    {
        Temperatures.Unit = value;
        Save();
    }

    partial void OnCloseToTrayChanged(bool value) => Save();

    private void Save()
    {
        if (!_loaded) return;

        if (_readError is not null)
        {
            SaveError = _readError;
            return;
        }

        _unsaved = true;
        if (Saving.IsCompleted) Saving = SaveAsync();
    }

    /// <summary>One save at a time: what changes meanwhile is saved together after it.</summary>
    private async Task SaveAsync()
    {
        while (_unsaved)
        {
            _unsaved = false;
            try
            {
                await _store.PersistAsync(new AppSettings(Theme, TemperatureUnit, CloseToTray));
                SaveError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SaveError = ex.Message;
            }
            catch (Exception ex) when (Crash.With(ex))
            {
            }
        }
    }
}
