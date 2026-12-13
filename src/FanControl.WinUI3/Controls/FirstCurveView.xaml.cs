using FanControl.WinUI3.Services;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

/// <summary>
/// The detail pane while no curve exists: what a first curve would do on this machine, now, and the way to make one.
/// </summary>
public sealed partial class FirstCurveView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(FirstCurveViewModel),
        typeof(FirstCurveView),
        new PropertyMetadata(null));

    public FirstCurveView()
    {
        InitializeComponent();
        Motion.AttachRise(this);
    }

    /// <summary>Asks to start the new-curve wizard.</summary>
    public event RoutedEventHandler? NewCurveRequested;

    public FirstCurveViewModel? ViewModel
    {
        get => (FirstCurveViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private void OnCreateClicked(object sender, RoutedEventArgs e) => NewCurveRequested?.Invoke(this, e);
}
