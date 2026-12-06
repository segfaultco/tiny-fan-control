using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

/// <summary>The Hardware page: the backends the service knows, and what each one found on this machine. Read-only.</summary>
public sealed partial class HardwareView : UserControl
{
    public static readonly DependencyProperty HardwareProperty = DependencyProperty.Register(
        nameof(Hardware),
        typeof(HardwareViewModel),
        typeof(HardwareView),
        new PropertyMetadata(null, (d, _) => ((HardwareView)d).OnHardwareChanged()));

    public HardwareView()
    {
        InitializeComponent();
        OnHardwareChanged();
    }

    public HardwareViewModel? Hardware
    {
        get => (HardwareViewModel?)GetValue(HardwareProperty);
        set => SetValue(HardwareProperty, value);
    }

    private void OnHardwareChanged() => Root.Visibility = Hardware is null ? Visibility.Collapsed : Visibility.Visible;
}
