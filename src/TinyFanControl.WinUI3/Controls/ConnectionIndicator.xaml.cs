using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.Services;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

/// <summary>Status dot and label for the service connection.</summary>
public sealed partial class ConnectionIndicator : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(MainViewModel), typeof(ConnectionIndicator), new PropertyMetadata(null));

    public ConnectionIndicator()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Bindings.Update();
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

        return ThemeResources.Brush(this, key);
    }
}
