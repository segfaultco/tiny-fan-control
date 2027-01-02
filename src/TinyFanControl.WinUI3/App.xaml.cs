using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Controls;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;
using WinUIEx;

namespace TinyFanControl.WinUI3;

/// <summary>
/// Tray-resident application. The tray icon lives for the whole process; the main window is created on demand
/// and hidden when closed. Exit only happens explicitly (tray menu or flyout, or closing the window with Keep in tray
/// off), or when an update replaces the app.
/// </summary>
public partial class App : Application
{
    private const uint TrayIconId = 1;

    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private MainViewModel? _viewModel;
    private bool _isExiting;

    public App()
    {
        InitializeComponent();

        UnhandledException += static (_, e) => Crash.With(e.Exception);

        DebugSnapshot.ApplyTheme(this);
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        Instance = this;
        UiDispatcher = DispatcherQueue.GetForCurrentThread();
    }

    public static App? Instance { get; private set; }

    public static DispatcherQueue? UiDispatcher { get; private set; }

    public MainViewModel ViewModel => _viewModel ?? throw new InvalidOperationException("The app has not launched yet.");

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var options = StartupOptions.FromArgs(Environment.GetCommandLineArgs());
        var demoHost = new DemoServiceHost(DebugSnapshot.Service);
        IDaemonClient client = options.Demo ? new DemoDaemonClient(options.DemoLaptop, DebugSnapshot.NoCurves, demoHost) : new PipeDaemonClient();
        IServiceHost host = options.Demo ? demoHost : new WindowsServiceHost();

        // The demo laptop starts as on a first run, so that the setup opens and offers to look for its fan's control.
        var profiles = options.Demo
            ? MachineProfileStore.InMemory(options.DemoLaptop ? null : DemoDaemonClient.Machine)
            : MachineProfileStore.ForCurrentUser();
        var settings = options.Demo ? AppSettingsStore.InMemory() : AppSettingsStore.ForCurrentUser();
        _viewModel = new MainViewModel(new TinyFanControlService(client, host), profiles, settings);

        // Queued, so that what noticed it is done with the windows before they close.
        _viewModel.Updates.Installing += static () => UiDispatcher!.TryEnqueue(Crash.Guard(() => Instance!.ExitApplication()));

        AppIcon.StartWatching(UiDispatcher!);
        CreateTrayIcon();
        Activate(options);
    }

    /// <summary>Handles the first launch and launches redirected from later processes.</summary>
    public void Activate(StartupOptions options)
    {
        if (!options.Background) ShowMainWindow();
    }

    /// <param name="itemId">Curve or fan to select, or null to keep the current selection.</param>
    public void ShowMainWindow(string? itemId = null)
    {
        _mainWindow ??= new MainWindow(ViewModel);

        if (itemId is not null) ViewModel.Select(itemId);

        if (_mainWindow.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        _mainWindow.AppWindow.Show();
        _mainWindow.Activate();
    }

    /// <summary>Exits once what is being saved is. That takes a moment only while another process holds the file open.</summary>
    public async void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;
        await ViewModel.WhenSavedAsync();

        AppIcon.Changed -= OnAppIconChanged;
        AppIcon.StopWatching();

        if (_trayIcon is not null)
        {
            _trayIcon.CloseFlyout();
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _mainWindow?.Close();
        if (_viewModel?.Service.Client is IDisposable disposable) disposable.Dispose();
        Exit();
    }

    private void CreateTrayIcon()
    {
        _trayIcon = new TrayIcon(TrayIconId, AppIcon.CurrentPath, "TinyFanControl");
        _trayIcon.Selected += (_, e) => e.Flyout = CreateStatusFlyout();
        _trayIcon.ContextMenu += (_, e) => e.Flyout = CreateContextMenu();
        _trayIcon.LeftDoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.IsVisible = true;
        AppIcon.Changed += OnAppIconChanged;
    }

    private void OnAppIconChanged(object? sender, EventArgs e) => _trayIcon?.SetIcon(AppIcon.CurrentPath);

    private Flyout CreateStatusFlyout()
    {
        var view = new TrayFlyoutView(ViewModel);
        view.OpenRequested += (_, itemId) =>
        {
            _trayIcon?.CloseFlyout();
            ShowMainWindow(itemId);
        };
        view.ExitRequested += (_, _) => ExitApplication();

        var presenter = new Style(typeof(FlyoutPresenter)) { BasedOn = ThemeResources.Style("TrayFlyoutPresenterStyle") };
        presenter.Setters.Add(ThemeSetter());
        var flyout = new Flyout { Content = view, FlyoutPresenterStyle = presenter };

        // Poll the service and update tray traces only while this flyout instance is visible.
        IDisposable? lease = null;
        flyout.Opened += (_, _) =>
        {
            ViewModel.IsTrayFlyoutOpen = true;
            lease ??= ViewModel.Service.BeginPolling();
        };
        flyout.Closed += (_, _) =>
        {
            lease?.Dispose();
            lease = null;
            ViewModel.IsTrayFlyoutOpen = false;
        };

        return flyout;
    }

    private MenuFlyout CreateContextMenu()
    {
        var open = new MenuFlyoutItem { Text = Strings.OpenApp, Icon = new FontIcon { Glyph = "" } };
        open.Click += (_, _) => ShowMainWindow();

        var exit = new MenuFlyoutItem { Text = Strings.Exit, Icon = new FontIcon { Glyph = "" } };
        exit.Click += (_, _) => ExitApplication();

        var presenter = new Style(typeof(MenuFlyoutPresenter));
        presenter.Setters.Add(ThemeSetter());
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = presenter };
        menu.Items.Add(open);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(exit);
        return menu;
    }

    /// <summary>The theme from the settings, for what the tray icon opens: it isn't in the main window's tree.</summary>
    private Setter ThemeSetter() => new(FrameworkElement.RequestedThemeProperty, ViewModel.Settings.Theme);
}
