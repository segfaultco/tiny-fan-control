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

/// <summary>How the app looks, and what it is. A change shows at once in the window behind.</summary>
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

    public string VersionText => $"Version {Feedback.Version}";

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
