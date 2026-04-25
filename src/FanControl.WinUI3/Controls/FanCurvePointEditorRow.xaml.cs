using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FanControl.WinUI3.Controls;

public sealed partial class FanCurvePointEditorRow : UserControl
{
    public event EventHandler? PointChanged;

    public event EventHandler? RemoveRequested;

    public double Temperature
    {
        get => TemperatureBox.Value;
        set => TemperatureBox.Value = value;
    }

    public double Percentage
    {
        get => PercentageBox.Value;
        set => PercentageBox.Value = value;
    }

    public FanCurvePointEditorRow()
    {
        InitializeComponent();
    }

    private void ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        PointChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveClicked(object sender, RoutedEventArgs e)
    {
        RemoveRequested?.Invoke(this, EventArgs.Empty);
    }
}
