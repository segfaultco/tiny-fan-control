using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>
/// One fan as the service reports it. Fans are edited through the curve that drives them; this holds readings, which
/// curve the fan follows, and its mode: a fan can be left to its firmware (Auto) whatever curve lists it.
/// </summary>
public sealed partial class FanViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private FanInfo _info;
    private FanControlDto? _describedControl;
    private bool _hasDescribedControl;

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
    [NotifyPropertyChangedFor(nameof(PlacedName))]
    public partial string ShortName { get; private set; } = "";

    [ObservableProperty]
    public partial string HardwareName { get; private set; } = "";

    [ObservableProperty]
    public partial DeviceIconKind Icon { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadOnly))]
    public partial bool IsControllable { get; private set; }

    public bool IsReadOnly => !IsControllable;

    /// <summary>What drives the fan and its limits, or null when it can only be monitored.</summary>
    public FanControlDto? Control => _info.Control;

    /// <summary>What drives the fan, in a few words, e.g. "Duty cycle", "4 levels", "Firmware curve, 7 steps".</summary>
    [ObservableProperty]
    public partial string ControlText { get; private set; } = "";

    /// <summary>True while the fan is left to its firmware, whatever curve lists it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeToggleText))]
    public partial bool IsAuto { get; private set; }

    /// <summary>Menu label offering the mode the fan isn't in now.</summary>
    public string ModeToggleText => IsAuto ? Strings.FollowThisCurve : Strings.LeaveToFirmware;

    /// <summary>What the fan was last set to, e.g. "62%", "Medium", "+18%" or "Table 30–90%"; "Auto" while its firmware runs it.</summary>
    [ObservableProperty]
    public partial string OutputText { get; private set; } = "";

    /// <summary>The error from the last mode change, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModeError))]
    public partial string? ModeError { get; private set; }

    public bool HasModeError => ModeError is not null;

    /// <summary>What a degraded fan runs against what it was set to, e.g. "Fan #1 · CPU cooler runs 20%, not 39%"; null while it runs what it was set to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDegraded))]
    public partial string? DegradedTitle { get; private set; }

    /// <summary>True when the fan doesn't run the duty it was set to, even after the service set it again.</summary>
    public bool IsDegraded => DegradedTitle is not null;

    [ObservableProperty]
    public partial string RpmText { get; private set; } = "";

    /// <summary>The curve the service drives this fan with, or null.</summary>
    [ObservableProperty]
    public partial string? CurveId { get; private set; }

    /// <summary>Measured speed in whole RPM, 0 when stopped or unknown. Fan icons turn at a pace set by it.</summary>
    [ObservableProperty]
    public partial double Rpm { get; private set; }

    /// <summary>False while the hardware gives no speed, which <see cref="Rpm"/> shows as 0.</summary>
    internal bool HasReading => _info.Rpm is not null;

    /// <summary>The measured speeds of the last 30 s, oldest first, null where none was read; empty when no curve has the fan.</summary>
    internal IReadOnlyList<float?> Recent => _info.Recent ?? [];

    /// <summary>What the service does with this fan right now, in a few words.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    /// <summary>Where the machine setup put the fan, e.g. "Front 2", or null when it isn't placed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlacedName), nameof(PlaceOrName))]
    public partial string? Placement { get; private set; }

    /// <summary>The name with the fan's place when it has one, e.g. "Fan #2 · Front 1", for chips that have room for one line.</summary>
    public string PlacedName => Placement is { } placement ? $"{ShortName} · {placement}" : ShortName;

    /// <summary>The fan's place when it has one, e.g. "Front 1", else its name: the shortest way to tell it apart.</summary>
    public string PlaceOrName => Placement ?? ShortName;

    /// <summary>The line under the fan's name: its place in the machine when known, else the hardware it's on.</summary>
    [ObservableProperty]
    public partial string LocationText { get; private set; } = "";

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => Name;

    internal void Update(FanInfo info)
    {
        _info = info;
        if (!string.Equals(info.Name, Name, StringComparison.Ordinal) ||
            !string.Equals(info.HardwareName, HardwareName, StringComparison.Ordinal))
        {
            Name = info.Name;
            HardwareName = info.HardwareName;
            ShortName = DeviceNames.Short(info.Name, info.HardwareName);
        }

        Icon = DeviceIcons.ForFan(info.Kind);
        IsControllable = info.IsControllable;
        if (!_hasDescribedControl || !Equals(info.Control, _describedControl))
        {
            _describedControl = info.Control;
            _hasDescribedControl = true;
            ControlText = DescribeControl(info.Control);
        }

        IsAuto = info.Mode == FanModeDto.Auto;
        CurveId = info.CurveId;
    }

    internal void UpdatePlacement(string? placement)
    {
        Placement = placement;
        LocationText = placement ?? HardwareName;
    }

    /// <summary>Blanks the readings once the service stops answering.</summary>
    internal void MarkStale()
    {
        _info = _info with { Rpm = null, Recent = null };
    }

    /// <summary>Re-reads values that change on every refresh, once every item is synced. Only values that differ notify.</summary>
    internal void RefreshLive()
    {
        RpmText = Format.Rpm(_info.Rpm);
        Rpm = System.Math.Round(_info.Rpm ?? 0);
        StatusText = FormatStatus();
        LocationText = Placement ?? HardwareName;
        OutputText = FormatOutput();
        DegradedTitle = _info.RunningPercentage is { } running
            ? Strings.FanRunsNot.With(PlacedName, Format.Percent(running), Format.Percent(_info.AppliedPercentage))
            : null;
    }

    /// <summary>Switches between following the fan's curve and leaving it to firmware (Auto).</summary>
    [RelayCommand]
    private Task ToggleModeAsync() => SetModeAsync(IsAuto ? FanModeDto.Curve : FanModeDto.Auto);

    /// <summary>Leaves the fan to its firmware (Auto), or lets its curve drive it again.</summary>
    [RelayCommand]
    private async Task SetModeAsync(FanModeDto mode)
    {
        ModeError = null;
        try
        {
            await _owner.Service.SetFanModeAsync(Id, mode);
        }
        catch (Exception ex)
        {
            ModeError = ex.Message;
        }
    }

    private static string DescribeControl(FanControlDto? control) => control?.Kind switch
    {
        null => Strings.MonitorOnly,
        ControlKindDto.Duty => Strings.DutyCycle,
        ControlKindDto.Levels => Strings.LevelCount(control.Levels.Count),
        ControlKindDto.FirmwareCurve => Strings.FirmwareCurveSteps.With(control.FirmwareTemperaturesC.Count),
        ControlKindDto.Boost => Strings.BoostUpTo.With(control.MaxPercent),
        _ => Strings.UnknownControl,
    };

    private string FormatOutput()
    {
        if (_info.Control is not { } control) return "";
        if (_info.Mode == FanModeDto.Auto) return Strings.Auto;

        return control.Kind switch
        {
            ControlKindDto.Levels when _info.AppliedLevel is { } level => control.Levels[level].Label,
            ControlKindDto.Boost when _info.AppliedPercentage is { } boost => $"+{boost:0}%",
            ControlKindDto.FirmwareCurve when _info.UploadedTable is [var first, .., var last] => Strings.TableRange.With(first, last),
            _ when _info.RunningPercentage is { } running => Strings.RunsNot.With(Format.Percent(running), Format.Percent(_info.AppliedPercentage)),
            _ when _info.AppliedPercentage is { } percentage => Format.Percent(percentage),
            _ => Strings.Auto,
        };
    }

    private string FormatStatus()
    {
        if (!_info.IsControllable) return Strings.MonitorOnly;
        if (_info.Mode == FanModeDto.Auto) return Strings.Auto;
        if (_info.CurveId is not { } curveId) return Strings.AutoNoCurve;
        return _owner.FindCurve(curveId) is { } curve ? Strings.Follows.With(curve.Name) : Strings.FollowsACurve;
    }
}
