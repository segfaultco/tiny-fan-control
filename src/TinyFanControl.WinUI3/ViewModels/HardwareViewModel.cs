using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

public sealed record DeviceTile(string Name, DeviceIconKind Icon, int Count, string Unit);

/// <summary>Each open backend owns the devices whose identifiers start with its ID and a colon.</summary>
public sealed partial class HardwareViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string BackendLabel { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackends), nameof(TileWidth))]
    public partial DeviceTile[] Tiles { get; private set; } = [];

    public bool HasBackends => Tiles.Length > 0;

    public double TileWidth => Tiles.Length == 1 ? 304 : 148;

    internal void Sync(ControlState state)
    {
        var active = state.Connection == ConnectionStatus.Connected
            ? state.Backends.Where(b => b.Probe == ProbeResultDto.Supported)
                .Select(b => b.Id).ToArray()
            : [];

        var tiles = active.SelectMany(id => Summarize(id, state)).ToArray();
        if (!Tiles.SequenceEqual(tiles)) Tiles = tiles;
        BackendLabel = state.Connection switch
        {
            ConnectionStatus.Connecting => "Connecting to service…",
            ConnectionStatus.Disconnected => "Service disconnected",
            _ when active.Length == 0 => "No active backends",
            _ when active.Length == 1 => "1 active backend",
            _ => $"{active.Length} active backends",
        };
    }

    private static IEnumerable<DeviceTile> Summarize(string id, ControlState state)
    {
        var prefix = $"{id}:";
        var name = DisplayName(id);
        var sensors = state.Sensors.Count(sensor => sensor.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var fans = state.Fans.Count(fan => fan.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        if (sensors > 0) yield return new(name, DeviceIconKind.Thermometer, sensors, sensors == 1 ? "sensor" : "sensors");
        if (fans > 0) yield return new(name, DeviceIconKind.Fan, fans, fans == 1 ? "fan" : "fans");
        if (fans == 0 && sensors == 0) yield return new(name, DeviceIconKind.Cpu, 0, "devices");
    }

    private static string DisplayName(string id) => id switch
    {
        "lhm" => "LibreHardwareMonitor",
        "dell-wmi" => "Dell WMI",
        "lenovo-wmi" => "Lenovo WMI",
        "asus-atk" => "ASUS ATK",
        "framework-ec" => "Framework EC",
        "ec" => "Embedded controller",
        "demo" => "Demo hardware",
        "sim" => "Simulated hardware",
        _ => id,
    };
}
