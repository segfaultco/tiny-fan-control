using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// The machine setup, shown in place of the curves and fans until it finishes or is skipped: the kind of machine,
/// then where each fan sits. Every answer redraws the machine on the right.
/// </summary>
public sealed partial class SetupView : UserControl
{
    private readonly MainViewModel _owner;
    private int _shownStep = -1;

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
        Unloaded += (_, _) => viewModel.PropertyChanged -= OnViewModelPropertyChanged;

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

    private void ShowStep()
    {
        var step = ViewModel.Step;
        var previous = _shownStep < 0 ? step : _shownStep;
        _shownStep = step;

        StepCount.Text = $"{step + 1} of {SetupViewModel.StepCount}";
        (StepTitle.Text, StepHelp.Text) = step == 0
            ? ("Which machine is this?", "It decides where fans can go in the next step. You can change it later from the sidebar.")
            : ("Where does each fan sit?", FansHelp(ViewModel.Kind));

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

    private static string FansHelp(MachineKind kind) => kind switch
    {
        MachineKind.Laptop => "Left and right as you face the screen. Each icon spins at its fan's live speed, so the one you can hear is easy to match.",
        MachineKind.Handheld => "Left and right as you hold it. Each icon spins at its fan's live speed, so the one you can hear is easy to match.",
        _ => "Front, top and rear as you face the case. Each icon spins at its fan's live speed, so the one you can see or hear is easy to match.",
    };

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
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FanPlacementViewModel fan) ViewModel.SelectedFan = fan;
    }

    private void OnModelSlotHovered(object? sender, FanPosition position) => ViewModel.HoverSlot(position);

    private void OnModelSlotClicked(object? sender, FanPosition position) => ViewModel.PlaceSelected(position);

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
