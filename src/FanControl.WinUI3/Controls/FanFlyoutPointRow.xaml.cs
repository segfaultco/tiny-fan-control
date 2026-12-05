using System;
using FanControl.WinUI3.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FanControl.WinUI3.Controls;

/// <summary>One curve point in the tray flyout: temperature and fan speed sliders.</summary>
public sealed partial class FanFlyoutPointRow : UserControl
{
    private bool _isUpdating;

    public FanFlyoutPointRow()
    {
        InitializeComponent();
    }

    public event EventHandler? PointEdited;

    public event EventHandler? RemoveRequested;

    public int Index { get; private set; }

    public double Temperature => TemperatureSlider.Value;

    public int Percentage => (int)Math.Round(PercentageSlider.Value);

    public void Update(int index, CurvePoint point, double minTemperature, double maxTemperature)
    {
        _isUpdating = true;
        try
        {
            Index = index;

            // Widen before narrowing so the slider never sees Minimum > Maximum.
            if (minTemperature > TemperatureSlider.Maximum)
            {
                TemperatureSlider.Maximum = maxTemperature;
                TemperatureSlider.Minimum = minTemperature;
            }
            else
            {
                TemperatureSlider.Minimum = minTemperature;
                TemperatureSlider.Maximum = maxTemperature;
            }

            TemperatureSlider.Value = point.TemperatureC;
            PercentageSlider.Value = point.Percentage;
            TemperatureText.Text = $"{point.TemperatureC:F0}°";
            PercentageText.Text = $"{point.Percentage}%";

            AutomationProperties.SetName(TemperatureSlider, $"Curve point {index + 1} temperature");
            AutomationProperties.SetName(PercentageSlider, $"Curve point {index + 1} speed");
            AutomationProperties.SetName(RemoveButton, $"Remove curve point {index + 1}");
        }
        finally
        {
            _isUpdating = false;
        }
    }

    private void OnTemperatureChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUpdating) PointEdited?.Invoke(this, EventArgs.Empty);
    }

    private void OnPercentageChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUpdating) PointEdited?.Invoke(this, EventArgs.Empty);
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs e)
    {
        RemoveRequested?.Invoke(this, EventArgs.Empty);
    }
}
