using CommunityToolkit.Mvvm.ComponentModel;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.ViewModels;

/// <summary>A temperature sensor, kept as one instance per id so pickers keep their selection across refreshes.</summary>
public sealed partial class SensorViewModel : ObservableObject
{
    public SensorViewModel(SensorInfo info)
    {
        Id = info.Id;
        Name = info.Name;
        TemperatureC = info.TemperatureC;
        TemperatureText = Format.Temperature(info.TemperatureC);
    }

    public string Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial float? TemperatureC { get; set; }

    /// <summary>Whole degrees, so it only notifies when the shown value changes, not on every reading.</summary>
    [ObservableProperty]
    public partial string TemperatureText { get; private set; } = "";

    partial void OnTemperatureCChanged(float? value) => TemperatureText = Format.Temperature(value);

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    internal void Update(SensorInfo info)
    {
        Name = info.Name;
        TemperatureC = info.TemperatureC;
    }
}
