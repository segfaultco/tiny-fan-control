using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

public sealed partial class DaemonStatusBar : UserControl
{
    private bool _isLoaded;

    public DaemonStatusBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        await RefreshStatusAsync();
    }

    private async void RefreshStatusClicked(object sender, RoutedEventArgs e)
    {
        await RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        CheckingRing.IsActive = true;
        StatusTitleText.Text = "Checking daemon connection";
        StatusDetailText.Text = "Trying to reach the background service.";

        try
        {
            using var cancellationSource = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var snapshot = await App.MessageDispatcher.RequestSnapshotAsync(cancellationSource.Token);

            StatusTitleText.Text = "Daemon connected";
            StatusDetailText.Text = $"Service online. {snapshot.Fans.Count} fans and {snapshot.Sensors.Count} sensors reported.";
        }
        catch (OperationCanceledException)
        {
            StatusTitleText.Text = "Daemon unavailable";
            StatusDetailText.Text = "Connection timed out while waiting for the background service.";
        }
        catch (Exception exception)
        {
            StatusTitleText.Text = "Daemon unavailable";
            StatusDetailText.Text = exception.Message;
        }
        finally
        {
            CheckingRing.IsActive = false;
        }
    }
}
