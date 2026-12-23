using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using Windows.System;

namespace TinyFanControl.WinUI3.Controls;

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
        var (saved, note) = await Feedback.SaveDiagnosticsAsync(viewModel.Service, SaveDiagnostics);
        if (saved)
        {
            DiagnosticsHint.Text = note;
        }
        else
        {
            Failure.Text = note;
            Failure.Visibility = Visibility.Visible;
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

        Failure.Text = Strings.ReportAt.With($"{Feedback.Repository.Host}{Feedback.Repository.AbsolutePath}/issues");
        Failure.Visibility = Visibility.Visible;
    }
}
