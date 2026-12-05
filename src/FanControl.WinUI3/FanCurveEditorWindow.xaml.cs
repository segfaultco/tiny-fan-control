using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;

namespace FanControl.WinUI3;

public sealed partial class FanCurveEditorWindow : WinUIEx.WindowEx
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
        AppWindow.SetIcon(App.IconPath);
        Editor.ApplyLaunchOptions(options);
    }

    public static FanCurveEditorWindow Show(FanCurveEditorLaunchOptions? options = null)
    {
        var window = new FanCurveEditorWindow(options);
        window.Closed += OnWindowClosed;
        OpenWindows.Add(window);
        window.Activate();
        return window;
    }

    public static void CloseAll()
    {
        foreach (var window in OpenWindows.ToArray())
        {
            window.Close();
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
