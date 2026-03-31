using System;
using System.Linq;
using System.Threading.Tasks;
using FanControl.Ipc;
using Microsoft.UI.Xaml;

namespace FanControl.WinUI3;

/// <summary>
/// An empty window that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        _ = ReloadAsync();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e)
    {
        await ReloadAsync();
    }

    private void StopClicked(object sender, RoutedEventArgs e)
    {
        App.Current.Exit();
    }

    private async Task ReloadAsync()
    {
        try
        {
            StatusText.Text = "Connecting to service...";
            var snapshot = await App.MessageDispatcher.RequestSnapshotAsync();
            BindSnapshot(snapshot);
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Service unavailable: {exception.Message}";
            CountsText.Text = "No hardware loaded yet.";
            DetailsText.Text = string.Empty;
        }
    }
        
    private void BindSnapshot(CurrentSnapshotMessage snapshot)
    {
        StatusText.Text = "Connected to service.";
        CountsText.Text = $"Fans: {snapshot.Fans.Count}  Sensors: {snapshot.Sensors.Count}  Curves: {snapshot.FanCurves.Count}";
        DetailsText.Text = string.Join(Environment.NewLine, snapshot.Fans.Select(fan =>
        {
            var appliedCurve = snapshot.FanCurves.FirstOrDefault(curve => string.Equals(curve.FanId, fan.Id, StringComparison.OrdinalIgnoreCase));
            var speed = fan.CurrentSpeed is null ? "n/a" : $"{fan.CurrentSpeed.Value:0.#}%";
            var mode = appliedCurve is null ? "manual" : $"curve -> {appliedCurve.SensorId}";
            return $"{fan.Name} ({fan.Id})  speed: {speed}  mode: {mode}";
        }));
    }
}
