using FanControl.WinUI3.Models;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FanControl.WinUI3.Controls;

/// <summary>Status dot and label for the service connection.</summary>
public sealed partial class ConnectionIndicator : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(MainViewModel), typeof(ConnectionIndicator), new PropertyMetadata(null));

    public ConnectionIndicator()
    {
        InitializeComponent();
    }

    public MainViewModel? ViewModel
    {
        get => (MainViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    // Instance method: x:Bind function bindings on the control's own members can't call statics.
    public Brush DotBrush(ConnectionStatus connection)
    {
        var key = connection switch
        {
            ConnectionStatus.Connected => "SystemFillColorSuccessBrush",
            ConnectionStatus.Disconnected => "SystemFillColorCriticalBrush",
            _ => "SystemFillColorNeutralBrush",
        };

        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Colors.Gray);
    }
}
