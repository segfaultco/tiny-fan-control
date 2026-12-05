using System;
using System.IO;
using FanControl.WinUI3.Controls;
using FanControl.WinUI3.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIEx;

namespace FanControl.WinUI3;

/// <summary>
/// Tray-resident application. The tray icon lives for the whole process; the main window is created on demand
/// and released when closed. Exit only happens explicitly (tray menu or flyout).
/// </summary>
public partial class App : Application
{
    private const uint TrayIconId = 1;

    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private IDisposable? _flyoutPolling;

    public App()
    {
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        Instance = this;
        UiDispatcher = DispatcherQueue.GetForCurrentThread();
    }

    public static App? Instance { get; private set; }

    public static DispatcherQueue? UiDispatcher { get; private set; }

    public static string IconPath { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "FanControl.ico");

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        CreateTrayIcon();
        Activate(StartupOptions.FromArgs(Environment.GetCommandLineArgs()));
    }

    /// <summary>Handles the first launch and launches redirected from later processes.</summary>
    public void Activate(StartupOptions options)
    {
        if (!options.TrayOnly) ShowMainWindow();
    }

    public void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            var window = new MainWindow();
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_mainWindow, window)) _mainWindow = null;
            };
            _mainWindow = window;
        }

        if (_mainWindow.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        _mainWindow.Activate();
    }

    public void ExitApplication()
    {
        _flyoutPolling?.Dispose();
        _flyoutPolling = null;

        if (_trayIcon is not null)
        {
            _trayIcon.CloseFlyout();
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _mainWindow?.Close();
        FanCurveEditorWindow.CloseAll();
        Exit();
    }

    private void CreateTrayIcon()
    {
        _trayIcon = new TrayIcon(TrayIconId, IconPath, "Fan Control");
        _trayIcon.Selected += (_, e) => e.Flyout = CreateStatusFlyout();
        _trayIcon.ContextMenu += (_, e) => e.Flyout = CreateContextMenu();
        _trayIcon.LeftDoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.IsVisible = true;
    }

    private Flyout CreateStatusFlyout()
    {
        var view = new TrayFlyoutView();
        view.OpenMainWindowRequested += (_, _) =>
        {
            _trayIcon?.CloseFlyout();
            ShowMainWindow();
        };
        view.ExitRequested += (_, _) => ExitApplication();

        var flyout = new Flyout
        {
            Content = view,
            FlyoutPresenterStyle = (Style)Resources["TrayFlyoutPresenterStyle"],
        };

        // Poll the daemon only while the flyout is visible.
        flyout.Opened += (_, _) => _flyoutPolling ??= FanControlService.Instance.BeginPolling();
        flyout.Closed += (_, _) =>
        {
            _flyoutPolling?.Dispose();
            _flyoutPolling = null;
        };

        return flyout;
    }

    private MenuFlyout CreateContextMenu()
    {
        var open = new MenuFlyoutItem { Text = "Open Fan Control", Icon = new FontIcon { Glyph = "" } };
        open.Click += (_, _) => ShowMainWindow();

        var exit = new MenuFlyoutItem { Text = "Exit", Icon = new FontIcon { Glyph = "" } };
        exit.Click += (_, _) => ExitApplication();

        var menu = new MenuFlyout();
        menu.Items.Add(open);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(exit);
        return menu;
    }
}
