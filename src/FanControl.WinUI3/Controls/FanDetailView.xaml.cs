using FanControl.WinUI3.Models;
using FanControl.WinUI3.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

/// <summary>Readings and curve editor for one fan.</summary>
public sealed partial class FanDetailView : UserControl
{
    public static readonly DependencyProperty FanProperty = DependencyProperty.Register(
        nameof(Fan),
        typeof(FanViewModel),
        typeof(FanDetailView),
        new PropertyMetadata(null, (d, _) => ((FanDetailView)d).OnFanChanged()));

    public FanDetailView()
    {
        InitializeComponent();

        foreach (var preset in CurvePresets.All)
        {
            var item = new MenuFlyoutItem { Text = preset.Name };
            item.Click += (_, _) => Fan?.ApplyPreset(preset);
            PresetsMenu.Items.Add(item);
        }

        OnFanChanged();
    }

    public FanViewModel? Fan
    {
        get => (FanViewModel?)GetValue(FanProperty);
        set => SetValue(FanProperty, value);
    }

    private void OnFanChanged() => Root.Visibility = Fan is null ? Visibility.Collapsed : Visibility.Visible;

    // x:Bind can't two-way bind SelectedItem (object) to a typed property, so selection flows back here.
    // Nulls are ignored: they come from the lists resetting, not from the user.
    private void OnSensorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Fan is { } fan && SensorBox.SelectedItem is SensorViewModel sensor) fan.SelectedSensor = sensor;
    }

    private void OnPointSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Fan is { } fan && PointList.SelectedItem is CurvePointViewModel point) fan.SelectedPoint = point;
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (Fan is { } fan) fan.ErrorMessage = null;
    }
}
