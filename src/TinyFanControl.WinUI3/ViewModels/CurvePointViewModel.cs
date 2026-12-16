using System;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// One editable curve point. Change it through <see cref="CurveViewModel.MovePoint"/>, which keeps the points
/// in temperature order.
/// </summary>
public sealed partial class CurvePointViewModel : ObservableObject
{
    public CurvePointViewModel(double temperatureC, double percentage)
    {
        TemperatureC = temperatureC;
        Percentage = percentage;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial double TemperatureC { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial double Percentage { get; set; }

    public string Label => $"{Temperatures.ToShown(TemperatureC):0}° → {Percentage:0}%";

    public CurvePoint ToModel() => new(TemperatureC, (int)Math.Round(Percentage));
}
