using System;
using System.Runtime.InteropServices;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FanControl.WinUI3.Controls;

/// <summary>How the app looks, starts and updates, and what it is. A change shows at once in the window behind.</summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private static readonly TimeSpan CopiedDuration = TimeSpan.FromSeconds(2.4);

    private readonly MainViewModel _owner;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _copiedTimer;

    public SettingsDialog(MainViewModel owner)
    {
        _owner = owner;
        InitializeComponent();
    }

    public SettingsViewModel Settings => _owner.Settings;

    public UpdateViewModel Updates => _owner.Updates;

    /// <summary>The user chose to install the update, which is asked about once this dialog has closed.</summary>
    public bool InstallRequested { get; private set; }

    public string VersionText => $"Version {Feedback.Version}";

    // The switches are previews. Describe what the app does today even though the switches are off.

    public string Upcoming => "Coming later";

    public string SignInText => "Fan Control currently starts in the tray at sign-in.";

    public string TrayText => "Closing the window keeps Fan Control in the tray.";

    public string AutomaticChecksText(bool hasUpdater, string? error) => (hasUpdater, error) switch
    {
        (false, _) => "This version doesn't check for updates.",
        // The engine's CheckInterval. Installing is never automatic.
        (true, null) => "Every 12 hours. You choose when to install.",
        (true, _) => $"Couldn't change this. {error}",
    };

    // Without an updater the switch is off only because it can't be on yet, so it doesn't say "Off".

    public string UpdateAvailability(bool hasUpdater) => hasUpdater ? "" : Upcoming;

    public string OffLabel(bool hasUpdater) => hasUpdater ? "Off" : "";

    public string OnLabel(bool hasUpdater) => hasUpdater ? "On" : "";

    /// <summary>What the updater does or found. A failed check says so, rather than an "Up to date" from before it.</summary>
    public string UpdateTitle(string status, bool hasCheckError, bool isBusy, bool hasAvailable) =>
        hasCheckError && !isBusy && !hasAvailable ? "Couldn't check for updates"
        : status.Length > 0 ? status
        : "Check for updates";

    public string UpdateDetail(string? checkError, string lastChecked) => checkError ?? lastChecked;

    public string InstallName(string? version) => version is null ? "Install the update" : $"Install version {version}";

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
            package.SetText(Feedback.SystemDetails(_owner));
            Clipboard.SetContent(package);
        }
        catch (COMException)
        {
            // Another app has the clipboard open.
            ShowFailure("Couldn't copy", "Another app is using the clipboard. Try again.");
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

        CopyButton.Content = "Copied";
        _copiedTimer.Start();

        FrameworkElementAutomationPeer.FromElement(CopyButton)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, "Copied", nameof(CopyButton));
    }

    private async void OnGitHubClicked(object sender, RoutedEventArgs e)
    {
        FailureBar.IsOpen = false;
        if (!await Launcher.LaunchUriAsync(Feedback.Repository))
        {
            ShowFailure("Couldn't open your browser", $"Fan Control is at {Feedback.Repository.Host}{Feedback.Repository.AbsolutePath}.");
        }
    }

    private void ShowFailure(string title, string message)
    {
        FailureBar.Title = title;
        FailureBar.Message = message;
        FailureBar.IsOpen = true;
    }
}
