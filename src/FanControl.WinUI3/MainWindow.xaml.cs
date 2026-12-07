using System;
using System.ComponentModel;
using System.Threading.Tasks;
using FanControl.WinUI3.Controls;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIEx;

namespace FanControl.WinUI3;

/// <summary>Curves, unassigned fans and hardware on the left; the selected curve, fan or hardware page on the right.</summary>
public sealed partial class MainWindow : WindowEx
{
    private IDisposable? _polling;
    private bool _syncingSelection;
    private bool _dialogOpen;

    public MainWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppIcon.Attach(this);

        // Keep readings fresh while the window can be seen; minimizing or hiding it returns the app to tray-only idle.
        Poll(true);
        VisibilityChanged += (_, e) => Poll(e.Visible);
        AppWindow.Changed += (window, e) =>
        {
            // Hiding doesn't count as a visibility change of the Window, only of its AppWindow.
            if (e.DidVisibilityChange) Poll(window.IsVisible);
        };
        viewModel.PropertyChanged += OnViewModelPropertyChanged;

        // Closing hides the window, to be shown again: WinUI never frees one, so a new one each time would leak 15 MB.
        AppWindow.Closing += (window, e) =>
        {
            e.Cancel = true;
            window.Hide();

            // In the tray nothing allocates, so no collection would come along to give the memory back.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        };
        Closed += (_, _) =>
        {
            Poll(false);
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        };

        // First run: nothing is known about the machine yet, so the setup comes first.
        if (viewModel.Profile is null) viewModel.OpenSetup();

        ShowSelection();
        ShowSetup(animate: false);
        DebugSnapshot.TryRun(this);
    }

    public MainViewModel ViewModel { get; }

    /// <summary>Opens the new-curve wizard, with <paramref name="fan"/> already picked when given.</summary>
    public async Task ShowNewCurveDialogAsync(FanViewModel? fan = null)
    {
        // Only one dialog can be open per window.
        if (_dialogOpen || Content?.XamlRoot is not { } root) return;

        _dialogOpen = true;
        try
        {
            await new NewCurveDialog(ViewModel, fan) { XamlRoot = root }.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void Poll(bool visible)
    {
        if (visible)
        {
            _polling ??= ViewModel.Service.BeginPolling();
        }
        else
        {
            _polling?.Dispose();
            _polling = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedItem)) ShowSelection();
        if (e.PropertyName == nameof(MainViewModel.Setup)) ShowSetup(animate: true);
    }

    /// <summary>
    /// The setup takes the workspace's place while it is open. One leaves at once as the other's contents rise in; the
    /// card on the right stays solid rather than blinking out between them.
    /// </summary>
    private void ShowSetup(bool animate)
    {
        if (ViewModel.Setup is { } setup)
        {
            if (SetupHost.Content is not SetupView { ViewModel: var shown } || !ReferenceEquals(shown, setup))
            {
                SetupHost.Content = new SetupView(ViewModel, setup);
            }

            SetupHost.Visibility = Visibility.Visible;
            Workspace.Visibility = Visibility.Collapsed;
            if (animate) ((SetupView)SetupHost.Content).RiseIn();
        }
        else
        {
            var firstRun = SetupHost.Content is SetupView { ViewModel.IsFirstRun: true };
            SetupHost.Content = null;
            SetupHost.Visibility = Visibility.Collapsed;
            Workspace.Visibility = Visibility.Visible;
            if (!animate) return;

            Motion.RiseIn(Sidebar, Motion.PageRise);
            Motion.RiseIn(Detail, Motion.PageRise);

            // The button that had focus went with the setup. After a first run, start at the curves; otherwise go back
            // to the button that opened it. Queued behind the layout: a list never shown before has no rows to focus.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (ViewModel.Setup is not null) return;
                if (!firstRun || !CurveList.Focus(FocusState.Programmatic)) MachineButton.Focus(FocusState.Programmatic);
            });
        }
    }

    private void OnMachineClicked(object sender, RoutedEventArgs e) => ViewModel.OpenSetup();

    /// <summary>One selection spans all three lists: picking in one clears the others.</summary>
    private void ShowSelection()
    {
        _syncingSelection = true;
        try
        {
            CurveList.SelectedItem = ViewModel.SelectedCurve;
            UnassignedList.SelectedItem = ViewModel.SelectedFan;
            HardwareList.SelectedItem = ViewModel.SelectedHardware is null ? null : HardwareItem;
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    // x:Bind can't two-way bind SelectedItem (object) to a typed property, so selection flows back here.
    // Nulls are ignored: they come from the lists resetting, not from the user.
    private void OnCurveSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSelection && CurveList.SelectedItem is CurveViewModel curve) ViewModel.SelectedItem = curve;
    }

    private void OnUnassignedSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSelection && UnassignedList.SelectedItem is FanViewModel fan) ViewModel.SelectedItem = fan;
    }

    private void OnHardwareSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSelection && HardwareList.SelectedItem is not null) ViewModel.SelectedItem = ViewModel.Hardware;
    }

    private async void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is not ThermalProfileViewModel profile) return;

        await ViewModel.SelectProfileAsync(profile);

        // A refused change must not leave the picker on a profile the firmware doesn't run.
        if (ViewModel.HasProfileError) ProfilePicker.SelectedItem = ViewModel.ActiveProfile;
    }

    private void OnUnassignedToggleClicked(object sender, RoutedEventArgs e)
    {
        var expand = UnassignedList.Visibility == Visibility.Collapsed;
        UnassignedList.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        UnassignedChevron.Glyph = expand ? "" : "";
    }

    private async void OnNewCurveClicked(object sender, RoutedEventArgs e) => await ShowNewCurveDialogAsync();

    private async void OnNewCurveForFanRequested(object? sender, FanViewModel fan) => await ShowNewCurveDialogAsync(fan);
}
