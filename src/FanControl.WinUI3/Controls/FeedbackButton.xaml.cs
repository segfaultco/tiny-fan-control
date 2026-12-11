using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FanControl.WinUI3.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace FanControl.WinUI3.Controls;

/// <summary>Opens a flyout that drafts a GitHub issue, for a problem or an idea.</summary>
public sealed partial class FeedbackButton : UserControl
{
    private string _details = "";

    public FeedbackButton()
    {
        InitializeComponent();
    }

    // Instance method: x:Bind function bindings on the control's own members can't call statics.
    public Visibility IsChecked(bool? isChecked) => isChecked == true ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Debug snapshots only: takes the flyout's content out of it, as it would open.</summary>
    internal UIElement DebugTakeFlyout()
    {
        OnOpening(null, EventArgs.Empty);
        var content = Panel.Content;
        Panel.Content = null;
        return content;
    }

    private void OnOpening(object? sender, object e)
    {
        _details = App.Instance?.ViewModel is { } viewModel ? Feedback.SystemDetails(viewModel) : "";
        Details.Text = _details;
        Failure.Visibility = Visibility.Collapsed;
    }

    private async void OnSaveDiagnosticsClicked(object sender, RoutedEventArgs e)
    {
        if (App.Instance?.ViewModel is not { } viewModel) return;

        Failure.Visibility = Visibility.Collapsed;
        SaveDiagnostics.IsEnabled = false; // it takes seconds
        SaveDiagnostics.Content = "Saving diagnostics…";
        try
        {
            var saved = await viewModel.Service.SaveDiagnosticsAsync();
            DiagnosticsHint.Text = $"Saved {Path.GetFileName(saved.Path)} on your desktop. It is text: look through it, then attach it to your report.";
            Process.StartAndForget(new ProcessStartInfo("explorer.exe", $"/select,\"{saved.Path}\""));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Failure.Text = $"Couldn't save the diagnostics: {exception.Message}";
            Failure.Visibility = Visibility.Visible;
        }
        finally
        {
            SaveDiagnostics.Content = "Save diagnostics";
            SaveDiagnostics.IsEnabled = true;
        }
    }

    private async void OnProblemClicked(object sender, RoutedEventArgs e) => await DraftAsync(FeedbackKind.Problem);

    private async void OnIdeaClicked(object sender, RoutedEventArgs e) => await DraftAsync(FeedbackKind.Idea);

    private async Task DraftAsync(FeedbackKind kind)
    {
        var details = IncludeDetails.IsChecked == true ? _details : "";
        if (await Launcher.LaunchUriAsync(Feedback.DraftIssue(kind, details)))
        {
            Panel.Hide();
            return;
        }

        Failure.Text = $"Couldn't open your browser. Report it at {Feedback.Repository.Host}{Feedback.Repository.AbsolutePath}/issues.";
        Failure.Visibility = Visibility.Visible;
    }
}
