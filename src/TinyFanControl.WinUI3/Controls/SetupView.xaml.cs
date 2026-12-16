using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>
/// The machine setup, shown in place of the curves and fans until it finishes or is skipped: the kind of machine,
/// then where each fan sits. Every answer redraws the machine on the right. A machine whose fans the service can't
/// control, but where it can look for their controls, gets a step for that in between.
/// </summary>
public sealed partial class SetupView : UserControl
{
    private SetupPage? _shownPage;
    private int _shownStepCount;

    /// <summary>A fan's place when its list of positions was opened.</summary>
    private FanPosition _openedOn;

    public SetupView(MainViewModel owner, SetupViewModel viewModel)
    {
        Owner = owner;
        ViewModel = viewModel;
        InitializeComponent();

        KindList.SelectedItem = viewModel.Choices.First(choice => choice.Kind == viewModel.Kind);
        FanList.SelectedItem = viewModel.SelectedFan;
        SkipButton.Content = viewModel.IsFirstRun ? "Skip setup" : "Cancel";
        Stage.SlotClicked += OnModelSlotClicked;
        Stage.FanClicked += OnModelFanClicked;
        Stage.SlotHovered += OnModelSlotHovered;

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.Finder.PropertyChanged += OnFinderPropertyChanged;
        viewModel.Discovery.PropertyChanged += OnDiscoveryPropertyChanged;
        Unloaded += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Finder.PropertyChanged -= OnFinderPropertyChanged;
            viewModel.Discovery.PropertyChanged -= OnDiscoveryPropertyChanged;
        };

        ShowStep();
        Loaded += (_, _) => KindList.Focus(FocusState.Programmatic);
    }

    public SetupViewModel ViewModel { get; }

    public MainViewModel Owner { get; }

    /// <summary>
    /// Plays the setup's entrance. The machine doesn't take part: its parts overlap, so fading it would show the ones
    /// behind through those in front.
    /// </summary>
    public void RiseIn()
    {
        Motion.RiseIn(Questions, Motion.PageRise);
        Motion.RiseIn(NamePlate, Motion.PageRise);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SetupViewModel.Page):
            case nameof(SetupViewModel.Pages):
            case nameof(SetupViewModel.Kind):
                ShowStep();
                break;
            case nameof(SetupViewModel.Groups):
                UpdateNoFans();
                break;
            case nameof(SetupViewModel.SelectedFan):
                if (!ReferenceEquals(FanList.SelectedItem, ViewModel.SelectedFan)) FanList.SelectedItem = ViewModel.SelectedFan;
                if (ViewModel.SelectedFan is { } fan) FanList.ScrollIntoView(fan);
                break;
        }
    }

    private void OnFinderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FanFinderViewModel.Status) when ViewModel.Page == SetupPage.Fans:
                ShowHelp();

                // This is how a screen reader hears that a fan sped up.
                FrameworkElementAutomationPeer.FromElement(FinderHelp)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                break;
            case nameof(FanFinderViewModel.IsAvailable):
                ShowHelp();
                break;
        }
    }

    private void OnDiscoveryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FanDiscoveryViewModel.View):
                DiagnosticsNote.Visibility = Visibility.Collapsed;
                ShowFindFooter();
                ShowHelp();
                if (ViewModel.Page == SetupPage.FindControls)
                {
                    FindStep.ChangeView(null, 0, null, disableAnimation: true);
                    Motion.RiseIn(FindStep);
                    FocusPage();
                }
                break;
            case nameof(FanDiscoveryViewModel.IsBusy):
            case nameof(FanDiscoveryViewModel.IsAccepted):
                ShowFindFooter();
                ShowHelp();
                break;
            case nameof(FanDiscoveryViewModel.ProgressText):
                // A screen reader hears each phase as it starts, not every second's progress.
                FrameworkElementAutomationPeer.FromElement(DiscoveryPhase)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                break;
        }
    }

    private void ShowStep()
    {
        var page = ViewModel.Page;
        var index = ViewModel.StepIndex;
        var count = ViewModel.StepCount;
        var previous = _shownPage ?? page;
        var previousIndex = ViewModel.IndexOf(previous);
        var countChanged = count != _shownStepCount;
        _shownPage = page;
        _shownStepCount = count;

        StepCount.Text = $"{index + 1} of {count}";
        StepTitle.Text = page switch
        {
            SetupPage.Machine => "Which machine is this?",
            SetupPage.FindControls => "Find fan controls",
            _ => "Where does each fan sit?",
        };
        ShowHelp();
        if (countChanged) ShowStepBars();

        Motion.FillBar(StepFill1, true, animate: false);
        var findIndex = ViewModel.IndexOf(SetupPage.FindControls);
        if (findIndex >= 0) Motion.FillBar(FindFill, index >= findIndex, animate: !countChanged && (index >= findIndex) != (previousIndex >= findIndex));
        var fansIndex = count - 1;
        Motion.FillBar(FansFill, index >= fansIndex, animate: !countChanged && page != previous && (index >= fansIndex) != (previousIndex >= fansIndex));

        KindList.Visibility = page == SetupPage.Machine ? Visibility.Visible : Visibility.Collapsed;
        FindStep.Visibility = page == SetupPage.FindControls ? Visibility.Visible : Visibility.Collapsed;
        FansStep.Visibility = page == SetupPage.Fans ? Visibility.Visible : Visibility.Collapsed;
        Motion.NotifyVisibilityChanged();

        // Only going from step to step moves the list alone; opening the setup moves the whole page.
        if (page != previous)
        {
            Motion.RiseIn(page switch
            {
                SetupPage.Machine => KindList,
                SetupPage.FindControls => FindStep,
                _ => FansStep,
            });
        }

        PlacementHint.Visibility = page == SetupPage.Machine ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Visibility = page == SetupPage.Machine ? Visibility.Collapsed : Visibility.Visible;
        ShowFindFooter();
        ErrorBar.IsOpen = false;
        UpdateNoFans();
    }

    /// <summary>One bar per step: the step to find fan controls takes the middle when this machine gets it.</summary>
    private void ShowStepBars()
    {
        var three = ViewModel.StepCount == 3;
        while (StepBars.ColumnDefinitions.Count < ViewModel.StepCount) StepBars.ColumnDefinitions.Add(new ColumnDefinition());
        while (StepBars.ColumnDefinitions.Count > ViewModel.StepCount) StepBars.ColumnDefinitions.RemoveAt(StepBars.ColumnDefinitions.Count - 1);

        FindTrack.Visibility = FindFill.Visibility = three ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(FansTrack, ViewModel.StepCount - 1);
        Grid.SetColumn(FansFill, ViewModel.StepCount - 1);
    }

    /// <summary>
    /// The footer's way on. On the step to find fan controls it skips the step, unless a control was found, so it
    /// doesn't compete with the step's own action.
    /// </summary>
    private void ShowFindFooter()
    {
        var page = ViewModel.Page;
        var skipping = page == SetupPage.FindControls && !ViewModel.Discovery.IsAccepted;
        NextButton.Content = page switch
        {
            SetupPage.Fans => "Finish",
            _ when skipping => "Skip this step",
            _ => "Next",
        };
        // While it looks or tests, Cancel on the step is the way out: the fan may be at a level the test wrote.
        var running = page == SetupPage.FindControls && ViewModel.Discovery.IsRunning;
        NextButton.IsEnabled = BackButton.IsEnabled = !running && !ViewModel.Discovery.IsBusy;
        NextButton.Style = skipping ? (Style)Application.Current.Resources["DefaultButtonStyle"] : (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetName(NextButton, page switch
        {
            SetupPage.Fans => "Finish setup",
            _ when skipping => "Skip finding fan controls",
            _ when ViewModel.NextPage == SetupPage.FindControls => "Next: find fan controls",
            _ => "Next: fan positions",
        });
    }

    private void ShowHelp()
    {
        var page = ViewModel.Page;
        // Results and progress describe themselves. Keep the introduction on the idle screen only.
        StepHelp.Visibility = page == SetupPage.FindControls && !ViewModel.Discovery.IsIdle
            ? Visibility.Collapsed : Visibility.Visible;
        StepHelp.Text = page switch
        {
            SetupPage.Machine => ViewModel.StepCount > 2
                ? "It decides where fans can go in the last step. You can change it later from the sidebar."
                : "It decides where fans can go in the next step. You can change it later from the sidebar.",
            SetupPage.FindControls => "No controllable fans detected. You can search for a control or skip this step.",
            _ => FansHelp(),
        };

        var finder = ViewModel.Finder;
        FinderHelp.Visibility = page == SetupPage.Fans && finder.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        FinderHelp.Text = finder.Status.Length > 0
            ? finder.Status
            : ViewModel.Fans.Count == 1
                ? "Press the fan icon to run it at full speed for up to a minute. Press it again to stop the test."
                : "To find a fan, press its icon. It runs at full speed for up to a minute. Place it, and the next one spins up.";
    }

    private string FansHelp()
    {
        var facing = ViewModel.Kind switch
        {
            MachineKind.Laptop => "Left and right as you face the screen.",
            MachineKind.Handheld => "Left and right as you hold it.",
            MachineKind.SmallFormFactor => "Front, top and bottom as you face the case.",
            _ => "Front, top and rear as you face the case.",
        };

        return ViewModel.Finder.IsAvailable
            ? facing
            : $"{facing} Each icon spins at its fan's live speed, so the one you can see or hear is easy to match.";
    }

    private void UpdateNoFans()
    {
        var none = ViewModel.Fans.Count == 0;
        NoFansNote.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        FanList.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnKindSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KindList.SelectedItem is MachineChoice choice) ViewModel.Kind = choice.Kind;
    }

    private void OnFanSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FanList.SelectedItem is FanPlacementViewModel fan) ViewModel.SelectedFan = fan;
    }

    /// <summary>Touch and keyboard have no hover to open the tooltip with.</summary>
    private void OnGroupHeaderClicked(object sender, RoutedEventArgs e)
    {
        if (ToolTipService.GetToolTip((DependencyObject)sender) is ToolTip tip) tip.IsOpen = true;
    }

    private void OnSpinUpClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: FanPlacementViewModel fan } button) return;

        ViewModel.ToggleSpinUp(fan);
        button.IsChecked = fan.IsSpinning; // the click checked it, whether or not the fan could be sped up
    }

    /// <summary>A combo box takes the click itself and doesn't select its row.</summary>
    private void OnPositionListOpened(object sender, object e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FanPlacementViewModel fan) return;

        _openedOn = fan.Position;
        ViewModel.SelectedFan = fan;
    }

    /// <summary>Placing a fan from its list moves on to the next one to speed up, as placing it on the model does.</summary>
    private void OnPositionListClosed(object sender, object e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FanPlacementViewModel fan) return;
        if (!ViewModel.Finder.IsRunning || fan != ViewModel.SelectedFan || !fan.IsPlaced || fan.Position == _openedOn) return;

        ViewModel.SelectNext();

        // After the list gave the focus back to the fan just placed.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(() =>
            (FanList.ContainerFromItem(ViewModel.SelectedFan) as Control)?.Focus(FocusState.Programmatic)));
    }

    private void OnModelSlotHovered(object? sender, FanPosition position) => ViewModel.HoverSlot(position);

    private void OnModelSlotClicked(object? sender, FanPlace place) => ViewModel.PlaceSelected(place);

    private void OnModelFanClicked(object? sender, string fanId)
    {
        if (ViewModel.Page == SetupPage.Fans) ViewModel.SelectFan(fanId);
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        ViewModel.Page = ViewModel.PreviousPage;
        FocusPage();
    }

    private void OnNextClicked(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsLastPage)
        {
            Close(save: true);
            return;
        }

        ViewModel.Page = ViewModel.NextPage;
        FocusPage();
    }

    private void FocusPage()
    {
        switch (ViewModel.Page)
        {
            case SetupPage.Machine:
                KindList.Focus(FocusState.Programmatic);
                break;
            case SetupPage.FindControls:
                // The step's first action, once the layout has it.
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(() =>
                {
                    if (!IsLoaded || ViewModel.Page != SetupPage.FindControls) return;
                    var first = FocusManager.FindFirstFocusableElement(FindStep) as Control ?? NextButton;
                    first.Focus(FocusState.Programmatic);
                }));
                break;
            default:
                FanList.Focus(FocusState.Programmatic);
                break;
        }
    }

    /// <summary>On a first run, skipping keeps what was picked so far, so the setup doesn't come back on every launch.</summary>
    private void OnSkipClicked(object sender, RoutedEventArgs e) => Close(save: ViewModel.IsFirstRun);

    private void Close(bool save)
    {
        try
        {
            Owner.CloseSetup(save);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
    }

    public static GridLength BarPart(double fraction) => new(fraction, GridUnitType.Star);

    private async void OnStartDiscoveryClicked(object sender, RoutedEventArgs e) => await ViewModel.Discovery.StartAsync();

    private async void OnCancelDiscoveryClicked(object sender, RoutedEventArgs e) => await ViewModel.Discovery.CancelAsync();

    // The service ranks the most likely match first. Only that action gets the accent.
    public static Style CandidateButtonStyle(bool first) =>
        (Style)Application.Current.Resources[first ? "AccentButtonStyle" : "DefaultButtonStyle"];

    private async void OnCandidateClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DiscoveryCandidateItem candidate) return;
        var discovery = ViewModel.Discovery;
        if (!candidate.CanTest)
        {
            await discovery.AcceptAsync(candidate);
            return;
        }

        // A new search can replace the candidates while the dialog is open.
        if (await CreateTestDialog(candidate).ShowAsync() == ContentDialogResult.Primary &&
            discovery.IsReady && discovery.Candidates.Any(item => ReferenceEquals(item, candidate)))
            await discovery.TestAsync(candidate);
    }

    private async void OnUseTestedClicked(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Discovery.PassedCandidate is { } candidate) await ViewModel.Discovery.AcceptAsync(candidate);
    }

    private void OnBackToCandidatesClicked(object sender, RoutedEventArgs e) => ViewModel.Discovery.ShowCandidates();

    private async void OnSaveDiagnosticsClicked(object sender, RoutedEventArgs e)
    {
        (_, DiagnosticsNote.Text) = await Feedback.SaveDiagnosticsAsync(Owner.Service, SaveDiagnosticsButton);
        DiagnosticsNote.Visibility = Visibility.Visible;
    }

    /// <summary>What the test does, step by step, with a button that names the action rather than a bare OK.</summary>
    private ContentDialog CreateTestDialog(DiscoveryCandidateItem candidate)
    {
        var steps = new StackPanel { Spacing = 8 };
        var lines = candidate.TestSteps;
        for (var i = 0; i < lines.Count; i++)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock
            {
                Text = $"{i + 1}",
                Foreground = ThemeResources.Brush(this, "TextFillColorSecondaryBrush"),
            });
            var text = new TextBlock { Text = lines[i], TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            steps.Children.Add(row);
        }

        var content = new StackPanel { Spacing = 16, MaxWidth = 440 };
        var control = new StackPanel { Spacing = 4 };
        control.Children.Add(new TextBlock
        {
            Text = candidate.Summary,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        control.Children.Add(new TextBlock { Text = "The test writes to the embedded controller.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(control);
        content.Children.Add(steps);
        content.Children.Add(new TextBlock
        {
            Text = candidate.Caution,
            TextWrapping = TextWrapping.Wrap,
        });

        return new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Test this fan control?",
            Content = content,
            PrimaryButtonText = "Run the test",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
    }

    /// <summary>Debug snapshots only: shows the step at <paramref name="step"/>, counted from 1 among this machine's.</summary>
    internal void DebugShowStep(int step) =>
        ViewModel.Page = ViewModel.Pages[Math.Clamp(step - 1, 0, ViewModel.Pages.Count - 1)];

    /// <summary>Debug snapshots only: opens the test's dialog for the first candidate that can be tested.</summary>
    internal Task DebugShowTestDialogAsync() =>
        ViewModel.Discovery.Candidates.FirstOrDefault(candidate => candidate.CanTest) is { } candidate
            ? CreateTestDialog(candidate).ShowAsync().AsTask()
            : Task.CompletedTask;
}
