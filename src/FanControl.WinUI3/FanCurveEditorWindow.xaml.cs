using System.Collections.Generic;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace FanControl.WinUI3;

public sealed partial class FanCurveEditorWindow : Window
{
    private static readonly HashSet<FanCurveEditorWindow> OpenWindows = [];

    public FanCurveEditorWindow()
        : this(null)
    {
    }

    public FanCurveEditorWindow(FanCurveEditorLaunchOptions? options)
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        Editor.ApplyLaunchOptions(options);
        ConfigureWindow();
    }

    public static FanCurveEditorWindow Show(FanCurveEditorLaunchOptions? options = null)
    {
        var window = new FanCurveEditorWindow(options);
        window.Closed += OnWindowClosed;
        OpenWindows.Add(window);
        window.Activate();
        return window;
    }

    private void ConfigureWindow()
    {
        AppWindow.Resize(new SizeInt32(1080, 760));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 640;
        }
    }

    private static void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (sender is not FanCurveEditorWindow window)
        {
            return;
        }

        window.Closed -= OnWindowClosed;
        OpenWindows.Remove(window);
    }
}
