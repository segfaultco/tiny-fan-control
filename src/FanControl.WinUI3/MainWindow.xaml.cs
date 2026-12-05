using System;
using FanControl.WinUI3.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace FanControl.WinUI3;

public sealed partial class MainWindow : Window
{
    private readonly IDisposable _polling;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        ConfigureWindow();

        // Keep hardware readings fresh while the window exists; closing it returns the app to tray-only idle.
        _polling = FanControlService.Instance.BeginPolling();
        Closed += (_, _) => _polling.Dispose();
    }

    private void ConfigureWindow()
    {
        AppWindow.SetIcon(App.IconPath);
        AppWindow.Resize(new SizeInt32(1040, 720));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 820;
            presenter.PreferredMinimumHeight = 560;
        }
    }
}
