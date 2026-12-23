using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>How the app looks, starts and updates, and what it is. A change shows at once in the window behind.</summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private static readonly TimeSpan CopiedDuration = TimeSpan.FromSeconds(2.4);

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _copiedTimer;

    public SettingsDialog(MainViewModel owner)
    {
        Owner = owner;
        InitializeComponent();
    }

    public MainViewModel Owner { get; }

    public SettingsViewModel Settings => Owner.Settings;

    public UpdateViewModel Updates => Owner.Updates;

    /// <summary>The user chose to install the update, which is asked about once this dialog has closed.</summary>
    public bool InstallRequested { get; private set; }

    public string VersionText => Strings.AppVersion.With(Feedback.Version);

    public string TrayText(bool closeToTray) => closeToTray
        ? Strings.CloseKeepsInTray
        : Strings.CloseExits;

    public string AutomaticChecksText(bool hasUpdater, string? error) => (hasUpdater, error) switch
    {
        (false, _) => Strings.NoUpdater,
        // The engine's CheckInterval. Installing is never automatic.
        (true, null) => Strings.CheckInterval,
        (true, _) => Strings.CouldNotChange.With(error),
    };

    // Without an updater the switch is off only because it can't be on yet, so it doesn't say "Off".

    public string UpdateAvailability(bool hasUpdater) => hasUpdater ? "" : Strings.ComingLater;

    public string OffLabel(bool hasUpdater) => hasUpdater ? Strings.Off : "";

    public string OnLabel(bool hasUpdater) => hasUpdater ? Strings.On : "";

    /// <summary>What the updater does or found. A failed check says so, rather than an "Up to date" from before it.</summary>
    public string UpdateTitle(string status, bool hasCheckError, bool isBusy, bool hasAvailable) =>
        hasCheckError && !isBusy && !hasAvailable ? Strings.CheckFailed
        : status.Length > 0 ? status
        : Strings.CheckForUpdates;

    public string UpdateDetail(string? checkError, string lastChecked) => checkError ?? lastChecked;

    public string InstallName(string? version) => version is null ? Strings.InstallTheUpdate : Strings.InstallVersion.With(version);

    // One thing to do next: check, or install what the check found. Neither while the updater is already at work.

    public Visibility CheckVisibility(bool isBusy, bool hasAvailable) => !isBusy && !hasAvailable ? Visibility.Visible : Visibility.Collapsed;

    public Visibility InstallVisibility(bool isBusy, bool hasAvailable) => !isBusy && hasAvailable ? Visibility.Visible : Visibility.Collapsed;

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Hide();

    private void OnInstallClicked(object sender, RoutedEventArgs e)
    {
        // Only one dialog can be open in a window, and installing asks first.
        InstallRequested = true;
        Hide();
    }

    private void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(Feedback.SystemDetails(Owner));
            Clipboard.SetContent(package);
        }
        catch (COMException)
        {
            // Another app has the clipboard open.
            ShowFailure(Strings.CopyFailed, Strings.ClipboardInUse);
            return;
        }

        FailureBar.IsOpen = false;
        if (_copiedTimer is null)
        {
            var label = CopyButton.Content;
            _copiedTimer = DispatcherQueue.CreateTimer();
            _copiedTimer.Interval = CopiedDuration;
            _copiedTimer.IsRepeating = false;
            _copiedTimer.Tick += (_, _) => CopyButton.Content = label;
        }

        CopyButton.Content = Strings.Copied;
        _copiedTimer.Start();

        FrameworkElementAutomationPeer.FromElement(CopyButton)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, Strings.Copied, nameof(CopyButton));
    }

    private async void OnGitHubClicked(object sender, RoutedEventArgs e)
    {
        FailureBar.IsOpen = false;
        if (!await Launcher.LaunchUriAsync(Feedback.Repository))
        {
            ShowFailure(Strings.BrowserFailed, Strings.RepositoryIsAt.With($"{Feedback.Repository.Host}{Feedback.Repository.AbsolutePath}"));
        }
    }

    private void ShowFailure(string title, string message)
    {
        FailureBar.Title = title;
        FailureBar.Message = message;
        FailureBar.IsOpen = true;
    }
}
