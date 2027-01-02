using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>Takes the whole window while the service can't be reached: what is wrong, and how to fix it.</summary>
public sealed partial class ServiceUnavailableView : UserControl
{
    public ServiceUnavailableView(MainViewModel owner)
    {
        Owner = owner;
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public MainViewModel Owner { get; }

    public ServiceUnavailableViewModel ViewModel => Owner.ServiceUnavailable;

    /// <summary>Called by the window whenever the page takes over.</summary>
    public void Arrive()
    {
        Note.Text = "";
        ShowDetails(ViewModel.Problem == ServiceProblem.Unknown);

        // Not the icon, whose overlapping parts would show through each other.
        Motion.RiseIn(Copy, Motion.PageRise);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(() =>
        {
            FocusAction();
            AnnounceProblem();
        }));
    }

    /// <summary>As <see cref="Motion.WhileShown"/>, and not behind the curves either: the page is kept once it goes.</summary>
    private static bool IsProgressAnimated(bool waiting, bool windowShown, AppPage page) =>
        Motion.WhileShown(waiting, windowShown && page == AppPage.ServiceUnavailable);

    private static Visibility VisibleWith(string text) => text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>With nothing known to do, checking again is the main action.</summary>
    private static Style CheckStyle(ServiceProblem problem) =>
        ThemeResources.Style(problem == ServiceProblem.Unknown ? "AccentButtonStyle" : "DefaultButtonStyle");

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ServiceUnavailableViewModel.Problem):
                // The bindings follow only after this, and focus can't go to a button that they have yet to show.
                var hadFocus = PrimaryButton.FocusState != FocusState.Unfocused || CheckButton.FocusState != FocusState.Unfocused;
                Bindings.Update();
                ShowDetails(ViewModel.Problem == ServiceProblem.Unknown);
                if (hadFocus) FocusAction();
                AnnounceProblem();
                break;

            // Once it is over the problem is read out again, for a check that changed nothing.
            case nameof(ServiceUnavailableViewModel.Activity) when ViewModel.IsIdle:
                AnnounceProblem();
                break;

            case nameof(ServiceUnavailableViewModel.Activity):
                Announce(ViewModel.ActivityText);
                break;

            case nameof(ServiceUnavailableViewModel.LastResult):
                Announce(ViewModel.ResultText);
                break;
        }
    }

    private void ShowDetails(bool show)
    {
        Details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Content = show ? Strings.ServiceHideDetails : Strings.ServiceShowDetails;
    }

    private void ShowNote(string text)
    {
        Note.Text = text;
        Announce(text);
    }

    private void FocusAction()
    {
        if (!PrimaryButton.Focus(FocusState.Programmatic)) CheckButton.Focus(FocusState.Programmatic);
    }

    private void AnnounceProblem() => Announce($"{ViewModel.Advice.Title}. {ViewModel.Advice.Text}");

    /// <summary>Has a screen reader say what changed, in place of what it was still saying about the page.</summary>
    private void Announce(string text)
    {
        if (Owner.Page != AppPage.ServiceUnavailable || text.Length == 0) return;

        FrameworkElementAutomationPeer.CreatePeerForElement(Headline).RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            text,
            nameof(ServiceUnavailableView));
    }

    private async void OnSaveDiagnosticsClicked(object sender, RoutedEventArgs e)
    {
        var (_, note) = await Feedback.SaveDiagnosticsAsync(Owner.Service, SaveDiagnosticsButton);
        ShowNote(note);
    }

    private async void OnReportClicked(object sender, RoutedEventArgs e)
    {
        if (await Feedback.OpenIssueAsync(FeedbackKind.Problem, Feedback.SystemDetails(Owner)) is { } note) ShowNote(note);
    }

    private void OnDetailsClicked(object sender, RoutedEventArgs e) => ShowDetails(Details.Visibility == Visibility.Collapsed);
}
