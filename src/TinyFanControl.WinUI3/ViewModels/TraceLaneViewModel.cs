using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// One lane of the tray flyout: a curve's sensor or one of its fans, with what it read over the last 30 s. Kept as one
/// instance per device while the curve has it, and only values that change notify.
/// </summary>
public sealed partial class TraceLaneViewModel(string deviceId) : ObservableObject
{
    /// <summary>Levels closer than this draw the same cells; a change smaller than it doesn't redraw the lane.</summary>
    private const double LevelTolerance = 0.002;

    public string DeviceId { get; } = deviceId;

    [ObservableProperty]
    public partial DeviceIconKind Icon { get; private set; }

    /// <summary>The first line: the sensor's name, or the fan's place in the machine, else its name.</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    /// <summary>The second line: "Sensor", or the fan's name, with "Auto" while its firmware runs it.</summary>
    [ObservableProperty]
    public partial string Subtitle { get; private set; } = "";

    /// <summary>The reading now, e.g. "52 °C" or "1,140 RPM"; a dash without one.</summary>
    [ObservableProperty]
    public partial string ValueText { get; private set; } = "";

    /// <summary>Each reading of the last 30 s as a fraction of the lane, oldest first; null where none was read.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<double?> Levels { get; private set; } = [];

    /// <summary>The lane as a sentence, for screen readers.</summary>
    [ObservableProperty]
    public partial string AccessibleName { get; private set; } = "";

    /// <summary>The id of a device a lane can show: a sensor or a fan.</summary>
    internal static string IdOf(ObservableObject device) => device switch
    {
        SensorViewModel sensor => sensor.Id,
        FanViewModel fan => fan.Id,
        _ => throw new ArgumentException($"A lane shows a sensor or a fan, not {device.GetType().Name}.", nameof(device)),
    };

    internal void Show(ObservableObject device)
    {
        switch (device)
        {
            case SensorViewModel sensor:
                ShowSensor(sensor);
                break;
            case FanViewModel fan:
                ShowFan(fan);
                break;
            default:
                throw new ArgumentException($"A lane shows a sensor or a fan, not {device.GetType().Name}.", nameof(device));
        }
    }

    private void ShowSensor(SensorViewModel sensor)
    {
        Icon = sensor.Icon;
        Title = sensor.ShortName;
        Subtitle = Strings.Sensor;
        ValueText = sensor.TemperatureText;
        SetLevels(TraceScale.Temperatures(sensor.Recent));
        AccessibleName = Describe(sensor.Recent, value => Format.Temperature(value));
    }

    private void ShowFan(FanViewModel fan)
    {
        Icon = fan.Icon;
        Title = fan.PlaceOrName;

        // The name is the title already when the fan has no place.
        var name = fan.Placement is null ? null : fan.ShortName;
        Subtitle = fan.IsAuto ? (name is null ? Strings.Auto : $"{name} · {Strings.Auto}") : name ?? fan.HardwareName;
        ValueText = fan.RpmText;
        SetLevels(TraceScale.Speeds(fan.Recent));
        AccessibleName = Describe(fan.Recent, value => Format.Rpm((float)value));
    }

    private void SetLevels(double?[] levels)
    {
        if (!SameLevels(levels, Levels)) Levels = levels;
    }

    private static bool SameLevels(double?[] now, IReadOnlyList<double?> before)
    {
        if (now.Length != before.Count) return false;

        for (var i = 0; i < now.Length; i++)
        {
            var same = (now[i], before[i]) switch
            {
                ({ } a, { } b) => Math.Abs(a - b) < LevelTolerance,
                (null, null) => true,
                _ => false,
            };
            if (!same) return false;
        }

        return true;
    }

    /// <summary>E.g. "CPU cooler, Fan #1: 1,140 RPM; over the last 30 s, 980 RPM to 1,400 RPM".</summary>
    private string Describe(IReadOnlyList<float?> recent, Func<double, string> format)
    {
        var range = TraceScale.Extremes(recent) is (var least, var most)
            ? Strings.LaneRange.With(format(least), format(most))
            : Strings.LaneNoReadings;
        return $"{Title}, {Subtitle}: {ValueText}; {range}";
    }
}
