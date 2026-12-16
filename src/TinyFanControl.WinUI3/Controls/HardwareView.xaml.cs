using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Controls;

public sealed partial class HardwareView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(MainViewModel), typeof(HardwareView), new PropertyMetadata(null));

    public HardwareView()
    {
        InitializeComponent();
        Loaded += (_, _) => ViewModel?.RefreshHardware();
    }

    public MainViewModel? ViewModel
    {
        get => (MainViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public event RoutedEventHandler? EditRequested;

    private void OnEditClicked(object sender, RoutedEventArgs e) => EditRequested?.Invoke(this, e);
}
