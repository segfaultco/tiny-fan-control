using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyFanControl.WinUI3.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;
using WinUIEx;
using WinUIEx.Messaging;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace TinyFanControl.WinUI3;

/// <summary>Curves and unassigned fans on the left; the selected one's page on the right.</summary>
public sealed partial class MainWindow : WindowEx
{
    /// <summary>The comma key (VK_OEM_COMMA), which <see cref="VirtualKey"/> doesn't name.</summary>
    private const VirtualKey Comma = (VirtualKey)188;

    private const uint WmActivate = 0x0006;
    private const uint WmShowWindow = 0x0018;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmWtsSessionChange = 0x02B1;
    private const uint WmDwmNcRenderingChanged = 0x031F;
    private const nuint PbtPowerSettingChange = 0x8013;
    private const nuint WtsSessionLock = 0x7;
    private const nuint WtsSessionUnlock = 0x8;
    private const uint DeviceNotifyWindowHandle = 0;
    private const uint NotifyForThisSession = 0;
    private const uint DwmwaCloaked = 14;
    private const uint EventObjectCloaked = 0x8017;
    private const uint EventObjectUncloaked = 0x8018;
    private const uint WinEventOutOfContext = 0;
    private const int ObjIdWindow = 0;

    private static readonly Guid GuidConsoleDisplayState = new(0x6fe69556, 0x704a, 0x47a0, 0x8f, 0x24, 0xc2, 0x8d, 0x93, 0x6f, 0xda, 0x47);

    private readonly WindowMessageMonitor _messages;
    private readonly nint _hwnd;
    private readonly nint _displayPowerNotify;
    private readonly bool _wtsRegistered;
    private readonly nint _cloakHook;

    /// <summary>What Windows calls when it cloaks the window, kept here from being collected.</summary>
    private readonly WinEventProc _cloakCallback;
    private bool _windowVisible = true;
    private bool _displayOff;
    private bool _sessionLocked;
    private bool _syncingSelection;
    private AppPage _shownPage;

    /// <summary>What holds the notices now: the sidebar or, while it is open, the setup.</summary>
    private Border _noticesIn;

    public MainWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        _noticesIn = NoticesHost;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppIcon.Attach(this);
        ApplyTheme();
        Root.ActualThemeChanged += (_, _) => ShowLogo();

        var openSettings = new KeyboardAccelerator { Key = Comma, Modifiers = VirtualKeyModifiers.Control };
        openSettings.Invoked += OnSettingsInvoked;
        Root.KeyboardAccelerators.Add(openSettings);

        // Keep readings fresh while the window can be seen; minimizing, hiding, cloaking on another virtual desktop,
        // locking the session or turning off the display returns the app to tray-only idle.
        _hwnd = this.GetWindowHandle();
        _messages = new WindowMessageMonitor(this);
        _messages.WindowMessageReceived += OnWindowMessageReceived;
        var displayGuid = GuidConsoleDisplayState;
        _displayPowerNotify = RegisterPowerSettingNotification(_hwnd, in displayGuid, DeviceNotifyWindowHandle);
        _wtsRegistered = WTSRegisterSessionNotification(_hwnd, NotifyForThisSession);

        // Windows sends the window no message when DWM cloaks or uncloaks it (e.g. switching virtual desktops).
        var threadId = GetWindowThreadProcessId(_hwnd, out var processId);
        _cloakCallback = OnWinEvent;
        if (threadId != 0)
        {
            _cloakHook = SetWinEventHook(
                EventObjectCloaked,
                EventObjectUncloaked,
                0,
                Marshal.GetFunctionPointerForDelegate(_cloakCallback),
                processId,
                threadId,
                WinEventOutOfContext);
        }

        UpdateWindowShown();
        VisibilityChanged += (_, e) =>
        {
            _windowVisible = e.Visible;
            UpdateWindowShown();
        };
        AppWindow.Changed += (_, e) =>
        {
            // Hiding doesn't count as a visibility change of the Window, only of its AppWindow.
            if (e.DidVisibilityChange || e.DidPresenterChange) UpdateWindowShown();
        };
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.Settings.PropertyChanged += OnSettingsPropertyChanged;

        // Closing hides the window, to be shown again: WinUI never frees one, so a new one each time would leak 15 MB.
        AppWindow.Closing += (window, e) =>
        {
            e.Cancel = true;

            // Without the tray, closing exits the app; the service keeps the curves. Queued, as Exit closes this window.
            if (!viewModel.Settings.KeepInTray)
            {
                DispatcherQueue.TryEnqueue(Crash.Guard(() => App.Instance!.ExitApplication()));
                return;
            }

            window.Hide();
            UpdateWindowShown();

            // In the tray nothing allocates, so no collection would come along to give the memory back.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        };
        Closed += (_, _) =>
        {
            viewModel.IsWindowShown = false;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Settings.PropertyChanged -= OnSettingsPropertyChanged;
            _messages.WindowMessageReceived -= OnWindowMessageReceived;
            _messages.Dispose();
            if (_displayPowerNotify != 0) UnregisterPowerSettingNotification(_displayPowerNotify);
            if (_wtsRegistered) WTSUnRegisterSessionNotification(_hwnd);
            if (_cloakHook != 0) UnhookWinEvent(_cloakHook);
        };

        // First run: nothing is known about the machine yet, so the setup comes first.
        if (viewModel.Profile is null && !viewModel.IsProfileUnread) viewModel.OpenSetup();

        ShowSelection();
        ShowSetup(animate: false);
        ShowPage();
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

        // Focus would move on to the next control in line: the machine button, which has nothing to do with the update.
        if (from is { FocusState: not FocusState.Unfocused }) FocusSelection();
        await ViewModel.Updates.InstallAsync();
    }

    /// <summary>Focuses what is selected in the sidebar, or else the Settings button; while the setup is open, its step.</summary>
    private void FocusSelection()
    {
        if (SetupHost.Visibility == Visibility.Visible && SetupHost.Content is SetupView setup)
        {
            setup.FocusPage();
            return;
        }

        if (Workspace.Visibility != Visibility.Visible) return;

        var list = ViewModel.SelectedFan is not null ? UnassignedList : CurveList;

        // A list that was just shown may have no rows to focus yet.
        list.UpdateLayout();
        if (!list.Focus(FocusState.Programmatic)) SettingsButton.Focus(FocusState.Programmatic);
    }

    private ContentDialog CreateInstallDialog()
    {
        var text = Strings.InstallText;
        var unsaved = ViewModel.Curves.Where(curve => curve.IsDirty).ToArray();
        if (unsaved.Length > 0)
        {
            text += "\n\n" + (unsaved.Length == 1 ? Strings.InstallLosesOne.With(unsaved[0].Name) : Strings.InstallLosesOther.With(unsaved.Length));
        }

        return new ContentDialog
        {
            RequestedTheme = Root.ActualTheme,
            Title = Strings.InstallTitle,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Install,
            CloseButtonText = Strings.Cancel,
            DefaultButton = unsaved.Length > 0 ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
    }

    /// <returns>What the user chose; None when the dialog couldn't open.</returns>
    private Task<ContentDialogResult> ShowDialogAsync(Func<ContentDialog> create) =>
        DialogHost.ShowAsync(Content?.XamlRoot, create);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedItem)) ShowSelection();
        if (e.PropertyName == nameof(MainViewModel.Page)) ShowPage();
        if (e.PropertyName == nameof(MainViewModel.Setup)) ShowSetup(animate: true);
        if (e.PropertyName == nameof(MainViewModel.ShowEmptyState)) Motion.NotifyVisibilityChanged();
    }

    /// <summary>
    /// Shows nothing, the page about the service, or the workspace, which may be covered by the setup. What a page covers stays
    /// as it was, with the edits in it.
    /// </summary>
    private void ShowPage()
    {
        var from = _shownPage;
        _shownPage = ViewModel.Page;
        ShowWorkspaceOrSetup();
        ServiceHost.Visibility = _shownPage == AppPage.ServiceUnavailable ? Visibility.Visible : Visibility.Collapsed;
        if (_shownPage == AppPage.ServiceUnavailable)
        {
            // Made when first needed, then kept: it follows the view model, which lives as long as the window.
            ServiceHost.Content ??= new ServiceUnavailableView(ViewModel);
            ((ServiceUnavailableView)ServiceHost.Content).Arrive();
        }

        Motion.NotifyVisibilityChanged();
        if (_shownPage != AppPage.Workspace || from == AppPage.Workspace) return;

        // The first answer mostly comes at once: the window then just opens with its contents, and nothing focused.
        if (from == AppPage.ServiceUnavailable) RiseInWorkspaceOrSetup();
        else if (!ViewModel.IsSetupOpen) return;

        // Nothing had focus, or what had it went with the page. Queued behind the layout: a list never shown has no rows.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(FocusSelection));
    }

    private void ShowWorkspaceOrSetup()
    {
        var shown = ViewModel.Page == AppPage.Workspace;
        SetupHost.Visibility = shown && ViewModel.IsSetupOpen ? Visibility.Visible : Visibility.Collapsed;
        Workspace.Visibility = shown && !ViewModel.IsSetupOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RiseInWorkspaceOrSetup()
    {
        if (SetupHost.Content is SetupView setup)
        {
            setup.RiseIn();
            return;
        }

        Motion.RiseIn(Sidebar, Motion.PageRise);
        Motion.RiseIn(Detail, Motion.PageRise);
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
                var view = new SetupView(ViewModel, setup);
                SetupHost.Content = view;
                MoveNotices(view.NoticesSlot);
            }

            ShowWorkspaceOrSetup();
            Motion.NotifyVisibilityChanged();
            if (animate) RiseInWorkspaceOrSetup();
        }
        else
        {
            var firstRun = SetupHost.Content is SetupView { ViewModel.IsFirstRun: true };
            MoveNotices(NoticesHost);
            SetupHost.Content = null;
            ShowWorkspaceOrSetup();
            Motion.NotifyVisibilityChanged();
            if (!animate) return;

            RiseInWorkspaceOrSetup();

            // The button that had focus went with the setup. After a first run, start at the curves; otherwise go back
            // to the button that opened it. Queued behind the layout: a list never shown before has no rows to focus.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Crash.Guard(() =>
            {
                if (ViewModel.Setup is not null) return;
                if (!firstRun || !CurveList.Focus(FocusState.Programmatic)) MachineButton.Focus(FocusState.Programmatic);
            }));
        }
    }

    private void MoveNotices(Border host)
    {
        if (ReferenceEquals(_noticesIn, host)) return;

        // An element can have only one parent: leave the old one first.
        _noticesIn.Child = null;
        host.Child = Notices;
        _noticesIn = host;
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
        AppTitleBar.IconSource = new ImageIconSource { ImageSource = new BitmapImage(new Uri($"ms-appx:///Assets/TinyFanControl.{variant}.ico")) };
    }

    private async void OnSettingsInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ShowSettingsAsync();
    }

    private async void OnSettingsClicked(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e) => await InstallUpdateAsync(InstallUpdateButton);

    private void OnUpdateNoticeClosed(InfoBar sender, object args) => ViewModel.Updates.Dismiss();

    private void OnEditMachine(object sender, RoutedEventArgs e)
    {
        MachineFlyout.Hide();
        ViewModel.OpenSetup();
    }

    private void OnMachineFlyoutOpened(object sender, object e) => ViewModel.IsHardwareFlyoutOpen = true;

    private void OnMachineFlyoutClosed(object sender, object e) => ViewModel.IsHardwareFlyoutOpen = false;

    /// <summary>One selection spans all the lists: picking in one clears the others.</summary>
    private void ShowSelection()
    {
        _syncingSelection = true;
        try
        {
            CurveList.SelectedItem = ViewModel.SelectedCurve;
            UnassignedList.SelectedItem = ViewModel.SelectedFan;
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
        Motion.NotifyVisibilityChanged();
    }

    private async void OnNewCurveClicked(object sender, RoutedEventArgs e) => await ShowNewCurveDialogAsync();

    private async void OnNewCurveForFanRequested(object? sender, FanViewModel fan) => await ShowNewCurveDialogAsync(fan);

    private void OnWindowMessageReceived(object? sender, WindowMessageEventArgs e)
    {
        switch (e.Message.MessageId)
        {
            case WmPowerBroadcast when e.Message.WParam == PbtPowerSettingChange && e.Message.LParam != 0:
                if (Marshal.PtrToStructure<Guid>(e.Message.LParam) != GuidConsoleDisplayState) return;
                _displayOff = Marshal.ReadInt32(e.Message.LParam, 20) == 0;
                break;

            case WmWtsSessionChange when e.Message.WParam is WtsSessionLock or WtsSessionUnlock:
                _sessionLocked = e.Message.WParam == WtsSessionLock;
                break;

            case WmActivate:
                // The low word is 0 when another window takes over.
                FanSpin.SetWindowActive((e.Message.WParam & 0xFFFF) != 0);
                break;

            case WmShowWindow:
            case WmDwmNcRenderingChanged:
                break;

            default:
                return;
        }

        UpdateWindowShown();
    }

    private void OnWinEvent(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime)
    {
        try
        {
            if (hwnd == _hwnd && idObject == ObjIdWindow) UpdateWindowShown();
        }
        catch (Exception exception) when (Crash.With(exception))
        {
        }
    }

    private void UpdateWindowShown()
    {
        var minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        var shown = _windowVisible && AppWindow.IsVisible && !minimized && !_displayOff && !_sessionLocked && !IsCloaked(_hwnd);
        ViewModel.IsWindowShown = shown;
    }

    private static bool IsCloaked(nint hwnd) =>
        hwnd != 0 && DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint RegisterPowerSettingNotification(nint hRecipient, in Guid powerSettingGuid, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterPowerSettingNotification(nint handle);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSRegisterSessionNotification(nint hWnd, uint dwFlags);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSUnRegisterSessionNotification(nint hWnd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, uint dwAttribute, out int pvAttribute, uint cbAttribute);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void WinEventProc(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint hmodWinEventProc,
        nint pfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(nint hWinEventHook);
}
