using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using FanControl.WinUI3.Controls;
using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinUIEx;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace FanControl.WinUI3;

/// <summary>Curves, unassigned fans and hardware on the left; the selected one's page on the right.</summary>
public sealed partial class MainWindow : WindowEx
{
    /// <summary>The comma key (VK_OEM_COMMA), which <see cref="VirtualKey"/> doesn't name.</summary>
    private const VirtualKey Comma = (VirtualKey)188;

    private bool _syncingSelection;
    private bool _dialogOpen;

    public MainWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppIcon.Attach(this);
        ApplyTheme();
        Root.ActualThemeChanged += (_, _) => ShowLogo();

        var openSettings = new KeyboardAccelerator { Key = Comma, Modifiers = VirtualKeyModifiers.Control };
        openSettings.Invoked += OnSettingsInvoked;
        Root.KeyboardAccelerators.Add(openSettings);

        // Keep readings fresh while the window can be seen; minimizing or hiding it returns the app to tray-only idle.
        viewModel.IsWindowShown = true;
        VisibilityChanged += (_, e) => viewModel.IsWindowShown = e.Visible;
        AppWindow.Changed += (window, e) =>
        {
            // Hiding doesn't count as a visibility change of the Window, only of its AppWindow.
            if (e.DidVisibilityChange) viewModel.IsWindowShown = window.IsVisible;
        };
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.Settings.PropertyChanged += OnSettingsPropertyChanged;

        // Closing hides the window, to be shown again: WinUI never frees one, so a new one each time would leak 15 MB.
        AppWindow.Closing += (window, e) =>
        {
            e.Cancel = true;

            // Without the tray, closing exits the app; the service keeps the curves. Queued, as Exit closes this window.
            if (!viewModel.Settings.CloseToTray)
            {
                DispatcherQueue.TryEnqueue(Crash.Guard(() => App.Instance!.ExitApplication()));
                return;
            }

            window.Hide();

            // In the tray nothing allocates, so no collection would come along to give the memory back.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        };
        Closed += (_, _) =>
        {
            viewModel.IsWindowShown = false;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        };

        // First run: nothing is known about the machine yet, so the setup comes first.
        if (viewModel.Profile is null) viewModel.OpenSetup();

        ShowSelection();
        ShowSetup(animate: false);
        DebugSnapshot.TryRun(this);
    }

    public MainViewModel ViewModel { get; }

    /// <summary>Opens the new-curve wizard, with <paramref name="fan"/> already picked when given.</summary>
    public Task ShowNewCurveDialogAsync(FanViewModel? fan = null) =>
        ShowDialogAsync(() => new NewCurveDialog(ViewModel, fan) { RequestedTheme = Root.ActualTheme });

    public async Task ShowSettingsAsync()
    {
        SettingsDialog? settings = null;
        await ShowDialogAsync(() => settings = new SettingsDialog(ViewModel));

        // Its Install button closed it: the question about installing needs the window to itself.
        if (settings is { InstallRequested: true }) await InstallUpdateAsync();
    }

    /// <summary>Asks whether to install the update, saying what that does, and starts to if the user agrees.</summary>
    public Task InstallUpdateAsync() => InstallUpdateAsync(from: null);

    /// <param name="from">The button that asked, which goes away once the install starts.</param>
    private async Task InstallUpdateAsync(Control? from)
    {
        if (await ShowDialogAsync(CreateInstallDialog) != ContentDialogResult.Primary) return;

        // Focus would move on to the next control in line: the thermal profile picker, where an arrow key changes the
        // firmware's fan profile.
        if (from is { FocusState: not FocusState.Unfocused }) FocusSelection();
        await ViewModel.Updates.InstallAsync();
    }

    /// <summary>Focuses what is selected in the sidebar, or else the Settings button.</summary>
    private void FocusSelection()
    {
        if (Workspace.Visibility != Visibility.Visible) return;

        var list = ViewModel.SelectedFan is not null ? UnassignedList : ViewModel.SelectedHardware is not null ? HardwareList : CurveList;
        if (!list.Focus(FocusState.Programmatic)) SettingsButton.Focus(FocusState.Programmatic);
    }

    private ContentDialog CreateInstallDialog()
    {
        var text = "Fan Control downloads the latest available version, closes and reopens in the tray. Your firmware controls the fans during installation.";
        var unsaved = ViewModel.Curves.Where(curve => curve.IsDirty).ToArray();
        if (unsaved.Length > 0)
        {
            var curves = unsaved.Length == 1 ? $"“{unsaved[0].Name}”" : Format.Count(unsaved.Length, "curve");
            text += $"\n\nUnapplied changes to {curves} will be lost.";
        }

        return new ContentDialog
        {
            RequestedTheme = Root.ActualTheme,
            Title = "Install the latest update?",
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Install",
            CloseButtonText = "Cancel",
            DefaultButton = unsaved.Length > 0 ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
    }

    /// <returns>What the user chose; None when the dialog couldn't open.</returns>
    private async Task<ContentDialogResult> ShowDialogAsync(Func<ContentDialog> create)
    {
        // Only one dialog can be open per window, and the curve page opens its own.
        if (_dialogOpen ||
            Content?.XamlRoot is not { } root ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is ContentDialog))
        {
            return ContentDialogResult.None;
        }

        _dialogOpen = true;
        try
        {
            var dialog = create();
            dialog.XamlRoot = root;
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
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
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(() =>
            {
                if (ViewModel.Setup is not null) return;
                if (!firstRun || !CurveList.Focus(FocusState.Programmatic)) MachineButton.Focus(FocusState.Programmatic);
            }));
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.Theme)) ApplyTheme();
    }

    private void ApplyTheme()
    {
        var theme = ViewModel.Settings.Theme;
        Root.RequestedTheme = theme;

        // The minimize, maximize and close buttons belong to Windows, not to the content.
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
        ShowLogo();
    }

    /// <summary>The icon source isn't in the window's tree, so a theme resource would follow Windows, not the window.</summary>
    private void ShowLogo()
    {
        var variant = Root.ActualTheme == ElementTheme.Dark ? "White" : "Black";
        AppTitleBar.IconSource = new ImageIconSource { ImageSource = new BitmapImage(new Uri($"ms-appx:///Assets/FanControl.{variant}.ico")) };
    }

    private async void OnSettingsInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ShowSettingsAsync();
    }

    private async void OnSettingsClicked(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e) => await InstallUpdateAsync((Control)sender);

    private void OnUpdateNoticeClosed(InfoBar sender, object args) => ViewModel.Updates.Dismiss();

    private void OnMachineClicked(object sender, RoutedEventArgs e) => ViewModel.OpenSetup();

    /// <summary>One selection spans all the lists: picking in one clears the others.</summary>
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
