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
    }

    public string Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TemperatureText))]
    public partial float? TemperatureC { get; set; }

    public string TemperatureText => Format.Temperature(TemperatureC);

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    internal void Update(SensorInfo info)
    {
        Name = info.Name;
        TemperatureC = info.TemperatureC;
    }
}
