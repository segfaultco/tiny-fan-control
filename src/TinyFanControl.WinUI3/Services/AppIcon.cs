using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// Chooses the app icon that contrasts with the taskbar: a black fan on a light taskbar, a white fan on a dark one.
/// The taskbar follows the Windows mode ("SystemUsesLightTheme"), not the app mode, so that is what is tracked.
/// </summary>
internal static partial class AppIcon
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string SystemUsesLightThemeValue = "SystemUsesLightTheme";
    private const uint RegNotifyChangeLastSet = 0x4;

    private static readonly string BlackIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "TinyFanControl.Black.ico");
    private static readonly string WhiteIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "TinyFanControl.White.ico");

    private static bool _lightTaskbar = ReadSystemUsesLightTheme();
    private static ManualResetEvent? _stopWatching;

    /// <summary>Raised on the UI thread when the taskbar theme flips and <see cref="CurrentPath"/> changes.</summary>
    public static event EventHandler? Changed;

    public static string CurrentPath => _lightTaskbar ? BlackIconPath : WhiteIconPath;

    /// <summary>Starts following taskbar theme changes. Call once from the UI thread.</summary>
    public static void StartWatching(DispatcherQueue dispatcher)
    {
        if (_stopWatching is not null) return;

        var stop = new ManualResetEvent(false);
        _stopWatching = stop;
        new Thread(() => Watch(dispatcher, stop)) { IsBackground = true, Name = "Taskbar theme watcher" }.Start();
    }

    public static void StopWatching()
    {
        _stopWatching?.Set();
        _stopWatching = null;
    }

    /// <summary>Sets the window's icon and keeps it in sync with the taskbar theme until the window closes.</summary>
    public static void Attach(Window window)
    {
        window.AppWindow.SetIcon(CurrentPath);

        EventHandler onChanged = (_, _) => window.AppWindow.SetIcon(CurrentPath);
        Changed += onChanged;
        window.Closed += (_, _) => Changed -= onChanged;
    }

    private static void Watch(DispatcherQueue dispatcher, ManualResetEvent stop)
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
        if (key is null) return; // No theme settings (pre-1903 Windows): the taskbar is always dark.

        using var changed = new AutoResetEvent(false);
        var lastSeen = ReadSystemUsesLightTheme(key);
        WaitHandle[] handles = [stop, changed];

        // The notification is one-shot, so re-arm it after every change. It must be armed from a thread that
        // stays alive, which is why this runs on a dedicated thread rather than the thread pool.
        while (RegNotifyChangeKeyValue(key.Handle, false, RegNotifyChangeLastSet, changed.SafeWaitHandle, true) == 0)
        {
            if (WaitHandle.WaitAny(handles) == 0) return;

            var light = ReadSystemUsesLightTheme(key);
            if (light == lastSeen) continue;
            lastSeen = light;

            dispatcher.TryEnqueue(Crash.Guard(() =>
            {
                if (_lightTaskbar == light) return;
                _lightTaskbar = light;
                Changed?.Invoke(null, EventArgs.Empty);
            }));
        }
    }

    private static bool ReadSystemUsesLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
        return key is not null && ReadSystemUsesLightTheme(key);
    }

    private static bool ReadSystemUsesLightTheme(RegistryKey key) =>
        key.GetValue(SystemUsesLightThemeValue) is int value && value != 0;

    [LibraryImport("advapi32.dll")]
    private static partial int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        uint dwNotifyFilter,
        SafeWaitHandle hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);
}
