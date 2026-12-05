namespace FanControl.TinyUI;

internal static class TrayFlyoutLifecycle
{
    public static event Action? Hidden;

    public static void NotifyHidden() => Hidden?.Invoke();
}
