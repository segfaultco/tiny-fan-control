using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// The machine setup, shown in place of the curves and fans until it finishes or is skipped: the kind of machine,
/// then where each fan sits. Every answer redraws the machine on the right.
/// </summary>
public sealed partial class SetupView : UserControl
{
    private readonly MainViewModel _owner;
    private int _shownStep = -1;

    /// <summary>A fan's place when its list of positions was opened.</summary>
    private FanPosition _openedOn;

    /// <summary>The fan just placed from its list, and when: the closing list gives the focus back to that fan's row.</summary>
    private FanPlacementViewModel? _placedFromList;
    private long _placedFromListAt;

    public SetupView(MainViewModel owner, SetupViewModel viewModel)
    {
        _owner = owner;
        ViewModel = viewModel;
        InitializeComponent();

        KindList.SelectedItem = viewModel.Choices.First(choice => choice.Kind == viewModel.Kind);
        FanList.SelectedItem = viewModel.SelectedFan;
        SkipButton.Content = viewModel.IsFirstRun ? "Skip setup" : "Cancel";
        Stage.SlotClicked += OnModelSlotClicked;
        Stage.FanClicked += OnModelFanClicked;
        Stage.SlotHovered += OnModelSlotHovered;

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.Fans.CollectionChanged += (_, _) => UpdateNoFans();
        viewModel.Finder.PropertyChanged += OnFinderPropertyChanged;
        Unloaded += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Finder.PropertyChanged -= OnFinderPropertyChanged;
        };

        ShowStep();
        Loaded += (_, _) => KindList.Focus(FocusState.Programmatic);
    }

    public SetupViewModel ViewModel { get; }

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
            case nameof(SetupViewModel.Step):
            case nameof(SetupViewModel.Kind):
                ShowStep();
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
            case nameof(FanFinderViewModel.Status) when ViewModel.Step == 1:
                ShowHelp();

                // This is how a screen reader hears that a fan sped up.
                FrameworkElementAutomationPeer.FromElement(FinderHelp)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                break;
            case nameof(FanFinderViewModel.IsAvailable):
            case nameof(FanFinderViewModel.IsRunning):
                ShowHelp();
                break;
        }
    }

    private void ShowStep()
    {
        var step = ViewModel.Step;
        var previous = _shownStep < 0 ? step : _shownStep;
        _shownStep = step;

        StepCount.Text = $"{step + 1} of {SetupViewModel.StepCount}";
        StepTitle.Text = step == 0 ? "Which machine is this?" : "Where does each fan sit?";
        ShowHelp();

        Motion.FillBar(StepFill1, true, animate: false);
        Motion.FillBar(StepFill2, step >= 1, animate: step != previous);

        KindList.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        FansStep.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;

        // Only going from step to step moves the list alone; opening the setup moves the whole page.
        if (step != previous) Motion.RiseIn(step == 0 ? KindList : FansStep);

        PlacementHint.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = step == 0 ? "Next" : "Finish";
        AutomationProperties.SetName(NextButton, step == 0 ? "Next: fan positions" : "Finish setup");
        ErrorBar.IsOpen = false;
        UpdateNoFans();
    }

    private void ShowHelp()
    {
        var step = ViewModel.Step;
        StepHelp.Text = step == 0
            ? "It decides where fans can go in the next step. You can change it later from the sidebar."
            : FansHelp();

        var finder = ViewModel.Finder;
        FinderHelp.Visibility = step == 1 && finder.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        FinderHelp.Text = finder.Status.Length > 0
            ? finder.Status
            : "To find a fan, press its icon: it runs at full speed for up to a minute. Place it, and the next one spins up.";
    }

    private string FansHelp()
    {
        var facing = ViewModel.Kind switch
        {
            MachineKind.Laptop => "Left and right as you face the screen.",
            MachineKind.Handheld => "Left and right as you hold it.",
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

    /// <summary>
    /// Focusing anything in a fan's row, its position list included, makes it the fan being placed. A combo box takes
    /// the click itself and doesn't select its row, so the row is found from what got focus.
    /// </summary>
    private void OnPlacementFocused(object sender, RoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not FanPlacementViewModel fan) return;

        // The click that follows selects the row.
        if (e.OriginalSource is ToggleButton { FocusState: FocusState.Pointer }) return;

        if (fan == _placedFromList && Environment.TickCount64 - _placedFromListAt < 500)
        {
            // Not someone coming back to the row, only its list closing.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusSelectedFan);
            return;
        }

        ViewModel.SelectedFan = fan;
    }

    private void FocusSelectedFan()
    {
        if (ViewModel.SelectedFan is { } fan) (FanList.ContainerFromItem(fan) as Control)?.Focus(FocusState.Programmatic);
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

    private void OnPositionListOpened(object sender, object e)
    {
        if ((sender as FrameworkElement)?.DataContext is FanPlacementViewModel fan) _openedOn = fan.Position;
    }

    /// <summary>Placing a fan from its list moves on to the next one to speed up, as placing it on the model does.</summary>
    private void OnPositionListClosed(object sender, object e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FanPlacementViewModel fan) return;
        if (!ViewModel.Finder.IsRunning || fan != ViewModel.SelectedFan || !fan.IsPlaced || fan.Position == _openedOn) return;

        _placedFromList = fan;
        _placedFromListAt = Environment.TickCount64;
        ViewModel.SelectNext();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusSelectedFan);
    }

    private void OnModelSlotHovered(object? sender, FanPosition position) => ViewModel.HoverSlot(position);

    private void OnModelSlotClicked(object? sender, FanPosition position)
    {
        ViewModel.PlaceSelected(position);

        // Focus left on the fan just placed would select it again when the window is next activated, and stop this one.
        if (ViewModel.Finder.IsRunning) FocusSelectedFan();
    }

    private void OnModelFanClicked(object? sender, string fanId)
    {
        if (ViewModel.Step == 1) ViewModel.SelectFan(fanId);
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        ViewModel.Step = 0;
        KindList.Focus(FocusState.Programmatic);
    }

    private void OnNextClicked(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Step == 0)
        {
            ViewModel.Step = 1;
            FanList.Focus(FocusState.Programmatic);
            return;
        }

        Close(save: true);
    }

    /// <summary>On a first run, skipping keeps what was picked so far, so the setup doesn't come back on every launch.</summary>
    private void OnSkipClicked(object sender, RoutedEventArgs e) => Close(save: ViewModel.IsFirstRun);

    private void Close(bool save)
    {
        try
        {
            _owner.CloseSetup(save);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
    }

    /// <summary>Debug snapshots only: shows a step with the first unplaced fan picked.</summary>
    internal void DebugShowStep(int step)
    {
        ViewModel.Step = step;
    }
}
