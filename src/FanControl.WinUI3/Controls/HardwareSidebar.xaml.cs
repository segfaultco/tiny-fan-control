using FanControl.WinUI3.Models;
using FanControl.WinUI3.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

public sealed partial class HardwareSidebar : UserControl
{
    private readonly FanControlService _service = FanControlService.Instance;
    private bool _subscribed;

    public HardwareSidebar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _service.Changed += OnServiceChanged;
            _subscribed = true;
        }

        Render();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed) return;
        _service.Changed -= OnServiceChanged;
        _subscribed = false;
    }

    private void OnServiceChanged() => DispatcherQueue.TryEnqueue(Render);

    private void Render()
    {
        var state = _service.State;
        SensorsList.ItemsSource = HardwareFormat.Sensors(state);
        FansList.ItemsSource = HardwareFormat.Fans(state);
    }
}
