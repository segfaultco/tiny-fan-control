using FanControl.TinyUI;
using FanControl.TinyUI.Components;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using static Microsoft.UI.Reactor.Factories;

ReactorApp.ShutdownPolicy = ShutdownPolicy.OnLastSurfaceClosed;

ReactorApp.Run(_ =>
{
    var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "FanControlTinyUI.ico");

    var tray = ReactorApp.OpenTrayIcon(new TrayIconSpec(
        Icon: WindowIcon.FromPath(iconPath),
        Tooltip: "Fan Control (TinyUI)",
        Key: WindowKey.Of("fan-control-tray")));

    var flyoutOpen = false;
    var recoverArmed = false;
    var lastClickAt = DateTime.MinValue;

    void ToggleFlyout()
    {
        if (flyoutOpen)
        {
            flyoutOpen = false;
            tray.HideFlyout();
        }
        else
        {
            flyoutOpen = true;
            recoverArmed = true;
            tray.ShowFlyout(Component<FanFlyoutPage>());
        }
    }

    void OnTrayClick()
    {
        var now = DateTime.UtcNow;
        if (now - lastClickAt < TimeSpan.FromMilliseconds(450)) return;
        lastClickAt = now;
        ToggleFlyout();
    }

    TrayFlyoutLifecycle.Hidden += () =>
    {
        if (!flyoutOpen) return;
        flyoutOpen = false;
        if (!recoverArmed) return;
        recoverArmed = false;
        DispatcherQueue.GetForCurrentThread().TryEnqueue(() =>
        {
            if (flyoutOpen) return;
            flyoutOpen = true;
            tray.ShowFlyout(Component<FanFlyoutPage>());
        });
    };

    tray.Click += (_, _) => OnTrayClick();
    tray.RightClick += (_, _) => ReactorApp.Exit();

    if (args.Contains("--flyout")) ToggleFlyout();
});
