using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>A temperature sensor, kept as one instance per id so pickers keep their selection across refreshes.</summary>
public sealed partial class SensorViewModel : ObservableObject
{
    public SensorViewModel(SensorInfo info)
    {
        Id = info.Id;
        Update(info);
        TemperatureText = Format.Temperature(info.TemperatureC);
    }

    public string Id { get; }

    /// <summary>Full name as the hardware reports it, for tooltips and screen readers.</summary>
    [ObservableProperty]
    public partial string Name { get; private set; } = "";

    /// <summary>The sensor's own name without the hardware in front, e.g. "Temperature #1".</summary>
    [ObservableProperty]
    public partial string ShortName { get; private set; } = "";

    [ObservableProperty]
    public partial string HardwareName { get; private set; } = "";

    [ObservableProperty]
    public partial DeviceIconKind Icon { get; private set; }

    /// <summary>Short word for the hardware ("CPU", "GPU"), used to suggest curve names.</summary>
    public string KindLabel { get; private set; } = "";

    [ObservableProperty]
    public partial float? TemperatureC { get; set; }

    /// <summary>Whole degrees, so it only notifies when the shown value changes, not on every reading.</summary>
    [ObservableProperty]
    public partial string TemperatureText { get; private set; } = "";

    partial void OnTemperatureCChanged(float? value) => TemperatureText = Format.Temperature(value);

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    /// <summary>Shows the reading in the unit the user switched to.</summary>
    internal void RefreshUnit() => TemperatureText = Format.Temperature(TemperatureC);

    internal void Update(SensorInfo info)
    {
        if (!string.Equals(info.Name, Name, StringComparison.Ordinal) ||
            !string.Equals(info.HardwareName, HardwareName, StringComparison.Ordinal))
        {
            Name = info.Name;
            HardwareName = info.HardwareName;
            ShortName = DeviceNames.Short(info.Name, info.HardwareName);
        }

        Icon = DeviceIcons.ForSensor(info.Kind);
        KindLabel = DeviceIcons.Label(info.Kind);
        TemperatureC = info.TemperatureC;
        Recent = info.Recent ?? [];
    }

    /// <summary>The readings of the last 30 s in °C, oldest first, null where none was read; empty when no curve reads it.</summary>
    internal IReadOnlyList<float?> Recent { get; private set; } = [];

    /// <summary>Blanks the readings once the service stops answering.</summary>
    internal void MarkStale()
    {
        TemperatureC = null;
        Recent = [];
    }
}
