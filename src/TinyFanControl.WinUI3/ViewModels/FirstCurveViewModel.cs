using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.WinUI3.Controls;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// The detail pane while no curve exists: a first curve drawn with this machine's own parts. The reading it would
/// follow, the starting shape lit at that reading, and the fans it could take over from their firmware.
/// </summary>
public sealed partial class FirstCurveViewModel : ObservableObject
{
    /// <summary>The most fans listed by name; the rest are counted.</summary>
    private const int ListedFanLimit = 3;

    private readonly MainViewModel _owner;

    public FirstCurveViewModel(MainViewModel owner) => _owner = owner;

    /// <summary>The picture for the sensor: its hardware, or a thermometer when there is none.</summary>
    [ObservableProperty]
    public partial DeviceIconKind SensorIcon { get; private set; } = DeviceIconKind.Thermometer;

    /// <summary>The sensor's reading, e.g. "52 °C", or a dash without one.</summary>
    [ObservableProperty]
    public partial string TemperatureText { get; private set; } = "—";

    /// <summary>The sensor's short name, or why there is none.</summary>
    [ObservableProperty]
    public partial string SensorName { get; private set; } = "";

    /// <summary>The sensor's full name, for its tooltip.</summary>
    [ObservableProperty]
    public partial string SensorFullName { get; private set; } = "";

    /// <summary>The starting shape, against the sensor's reading, as the wizard offers it.</summary>
    [ObservableProperty]
    public partial PresetChoice Shape { get; private set; } = new(CurvePresets.Default, double.NaN);

    /// <summary>The first few fans a first curve could drive.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoControllableFans))]
    public partial IReadOnlyList<FanViewModel> ListedFans { get; private set; } = [];

    /// <summary>No fan here can be controlled, so there are none to list.</summary>
    public bool HasNoControllableFans => ListedFans.Count == 0;

    /// <summary>"+2 more", or empty when every fan is listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreFans))]
    public partial string MoreFansText { get; private set; } = "";

    public bool HasMoreFans => MoreFansText.Length > 0;

    internal void RefreshLive()
    {
        // The CPU is what most first curves follow; otherwise the first sensor that reads anything.
        var sensor = _owner.Sensors.FirstOrDefault(candidate => candidate.Icon == DeviceIconKind.Cpu && candidate.TemperatureC is not null)
            ?? _owner.Sensors.FirstOrDefault(candidate => candidate.TemperatureC is not null)
            ?? _owner.Sensors.FirstOrDefault();

        SensorIcon = sensor?.Icon ?? DeviceIconKind.Thermometer;
        TemperatureText = sensor?.TemperatureText ?? "—";
        SensorName = sensor?.ShortName ?? Strings.NoTemperatureSensor;
        SensorFullName = sensor?.Name ?? SensorName;
        Shape = Shape with { NowTemperatureC = sensor?.TemperatureC ?? double.NaN };

        var controllable = _owner.UnassignedFans.Where(fan => fan.IsControllable).ToArray();
        var listed = controllable.Take(ListedFanLimit).ToArray();

        // A new list only when the fans change: rebuilding it on every reading would restart their spin.
        if (!listed.SequenceEqual(ListedFans)) ListedFans = listed;
        MoreFansText = controllable.Length > listed.Length ? Strings.MoreFans.With(controllable.Length - listed.Length) : "";
    }
}
