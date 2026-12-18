using System;
using System.IO;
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

    public SettingsViewModel(AppSettingsStore store)
    {
        _store = store;
        (Theme, TemperatureUnit, CloseToTray) = store.Rehydrate();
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

        try
        {
            _store.Persist(new AppSettings(Theme, TemperatureUnit, CloseToTray));
            SaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = ex.Message;
        }
    }
}
