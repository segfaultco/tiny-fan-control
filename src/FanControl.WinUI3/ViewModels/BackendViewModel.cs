using System;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// One hardware backend the service knows, and what its probe found on this machine. Read-only: the service's
/// configuration chooses the backends.
/// </summary>
public sealed partial class BackendViewModel : ObservableObject
{
    public BackendViewModel(CurrentSnapshotMessage.BackendDto info, ControlState state)
    {
        Id = info.Id;
        Update(info, state);
    }

    /// <summary>The backend's id as the service names it, e.g. "lhm".</summary>
    public string Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnsupported))]
    public partial bool IsSupported { get; private set; }

    public bool IsUnsupported => !IsSupported;

    [ObservableProperty]
    public partial string StateText { get; private set; } = "";

    /// <summary>Why the probe accepted or rejected the backend, in the service's words.</summary>
    [ObservableProperty]
    public partial string Reason { get; private set; } = "";

    [ObservableProperty]
    public partial string FanCountText { get; private set; } = "";

    [ObservableProperty]
    public partial string SensorCountText { get; private set; } = "";

    internal void Update(CurrentSnapshotMessage.BackendDto info, ControlState state)
    {
        IsSupported = info.Probe == ProbeResultDto.Supported;
        StateText = IsSupported ? "Supported" : "Unsupported";
        Reason = info.Reason;

        // A fan names the backend it came from; a sensor id starts with the backend's id and a colon.
        FanCountText = state.Fans.Count(fan => string.Equals(fan.BackendId, Id, StringComparison.OrdinalIgnoreCase))
            .ToString(CultureInfo.CurrentCulture);
        SensorCountText = state.Sensors.Count(sensor => sensor.Id.StartsWith($"{Id}:", StringComparison.OrdinalIgnoreCase))
            .ToString(CultureInfo.CurrentCulture);
    }
}
