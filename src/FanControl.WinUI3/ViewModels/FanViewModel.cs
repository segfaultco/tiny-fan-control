using CommunityToolkit.Mvvm.ComponentModel;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.ViewModels;

/// <summary>
/// One fan as the service reports it. Fans are edited through the curve that drives them; this only holds readings
/// and which curve, if any, the fan follows.
/// </summary>
public sealed partial class FanViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private FanInfo _info;

    public FanViewModel(MainViewModel owner, FanInfo info)
    {
        _owner = owner;
        _info = info;
        Id = info.Id;
        Update(info);
    }

    public string Id { get; }

    // Stored rather than computed so that a refresh notifies only the values that changed: every notification costs
    // a binding update in each list and view that shows the fan.

    /// <summary>Full name as the hardware reports it, for tooltips and screen readers.</summary>
    [ObservableProperty]
    public partial string Name { get; private set; } = "";

    /// <summary>The fan's own name without the hardware in front, e.g. "Fan #2".</summary>
    [ObservableProperty]
    public partial string ShortName { get; private set; } = "";

    [ObservableProperty]
    public partial string HardwareName { get; private set; } = "";

    [ObservableProperty]
    public partial DeviceIconKind Icon { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadOnly))]
    public partial bool IsControllable { get; private set; }

    public bool IsReadOnly => !IsControllable;

    [ObservableProperty]
    public partial string RpmText { get; private set; } = "";

    /// <summary>The curve the service drives this fan with, or null.</summary>
    [ObservableProperty]
    public partial string? CurveId { get; private set; }

    /// <summary>Measured speed in whole RPM, 0 when stopped or unknown. Fan icons turn at a pace set by it.</summary>
    [ObservableProperty]
    public partial double Rpm { get; private set; }

    /// <summary>What the service does with this fan right now, in a few words.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    internal void Update(FanInfo info)
    {
        _info = info;
        Name = info.Name;
        ShortName = DeviceNames.Short(info.Name, info.HardwareName);
        HardwareName = info.HardwareName;
        Icon = DeviceIcons.ForFan(info.Kind);
        IsControllable = info.IsControllable;
        CurveId = info.CurveId;
    }

    /// <summary>Blanks the readings once the service stops answering.</summary>
    internal void MarkStale()
    {
        _info = _info with { Rpm = null };
    }

    /// <summary>Re-reads values that change on every refresh, once every item is synced. Only values that differ notify.</summary>
    internal void RefreshLive()
    {
        RpmText = Format.Rpm(_info.Rpm);
        Rpm = System.Math.Round(_info.Rpm ?? 0);
        StatusText = FormatStatus();
    }

    private string FormatStatus()
    {
        if (!_info.IsControllable) return "Monitor only";
        if (_info.CurveId is not { } curveId) return "Not managed";
        return _owner.FindCurve(curveId) is { } curve ? $"Follows {curve.Name}" : "Follows a curve";
    }
}
