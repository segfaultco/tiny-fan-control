using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.ViewModels;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// In-memory stand-in for the service, used with <c>--demo</c> to work on the UI without the service or fan
/// hardware. It has every kind of fan control and three thermal profiles. Never used as a fallback: real launches
/// show the service as unavailable instead of fake fans.
/// With <c>--demo-laptop</c> it is a laptop whose fan nothing controls yet instead, where the service can look for the
/// fan's control: the search, the test and the outcomes are made up, in partial class <c>DemoDaemonClient</c>'s
/// discovery file.
/// </summary>
public sealed partial class DemoDaemonClient : IDaemonClient
{
    private const float UnmanagedPercentage = 40f;
    private const double SpinUpSeconds = 1.5;
    private const int IdentifyLimitMs = FanFinderViewModel.LimitSeconds * 1000;
    private const string FirmwareCurveSensorId = "demo:temp-gpu";
    private const string Board = "Nuvoton NCT6798D";
    private const string Cpu = "AMD Ryzen 7 7700X";
    private const string Gpu = "AMD Radeon RX 9070 XT";

    private static readonly FanControlDto Duty = new(ControlKindDto.Duty, 100f, [], [], []);

    private static readonly FanControlDto Boost = new(ControlKindDto.Boost, 50f, [], [], []);

    private static readonly FanControlDto Levels = new(
        ControlKindDto.Levels,
        100f,
        (FanLevelDto[])[new("Off", 0f), new("Low", 35f), new("Medium", 65f), new("High", 100f)],
        [],
        []);

    private static readonly FanControlDto FirmwareCurve = new(
        ControlKindDto.FirmwareCurve,
        100f,
        [],
        (float[])[30f, 40f, 50f, 60f, 70f, 80f, 90f],
        (int[])[20, 20, 20, 20, 20, 20, 20]);

    private static readonly (string Id, string Hardware, HardwareKindDto Kind, string Name, FanControlDto? Control, float MaxRpm)[] TowerFans =
    [
        ("demo:fan-1", Board, HardwareKindDto.Motherboard, "Fan #1", Duty, 2200f),
        ("demo:fan-2", Board, HardwareKindDto.Motherboard, "Fan #2", Duty, 1600f),
        ("demo:fan-3", Board, HardwareKindDto.Motherboard, "Fan #3", Boost, 1500f),
        ("demo:fan-4", Board, HardwareKindDto.Motherboard, "Fan #4", Levels, 1400f),
        ("demo:fan-5", Board, HardwareKindDto.Motherboard, "Fan #5", null, 1200f),
        ("demo:fan-6", Board, HardwareKindDto.Motherboard, "Fan #6", Duty, 1300f),
        ("demo:fan-7", Board, HardwareKindDto.Motherboard, "Fan #7", Duty, 0f),
        ("demo:fan-gpu", Gpu, HardwareKindDto.Gpu, "Fan", FirmwareCurve, 3000f),
    ];

    /// <summary>
    /// Fans that stop below a duty, in percent, as many do to be quiet: Fan #6 reads 0 RPM at the duty the firmware gives
    /// it. Fan #7 is a header with nothing on it, which reads 0 RPM at any duty.
    /// </summary>
    private static readonly Dictionary<string, float> StopsBelow = new(StringComparer.OrdinalIgnoreCase) { ["demo:fan-6"] = 50f };

    private static readonly (string Id, string Hardware, HardwareKindDto Kind, string Name, float BaseTemperatureC)[] TowerSensors =
    [
        ("demo:temp-cpu", Cpu, HardwareKindDto.Cpu, "Core (Tctl/Tdie)", 52f),
        ("demo:temp-gpu", Gpu, HardwareKindDto.Gpu, "GPU Core", 58f),
        ("demo:temp-gpu-hotspot", Gpu, HardwareKindDto.Gpu, "GPU Hot Spot", 66f),
        ("demo:temp-board", Board, HardwareKindDto.Motherboard, "Temperature #1", 36f),
    ];

    /// <summary>The demo machine as if the setup had run: a tower with every fan placed.</summary>
    public static MachineProfile Machine { get; } = new(
        MachineKind.Tower,
        new Dictionary<string, FanPlace>(StringComparer.OrdinalIgnoreCase)
        {
            ["demo:fan-1"] = new(FanPosition.CpuCooler, 0),
            ["demo:fan-2"] = new(FanPosition.Front, 0),
            ["demo:fan-3"] = new(FanPosition.Front, 1),
            ["demo:fan-4"] = new(FanPosition.Rear, 0),
            ["demo:fan-5"] = new(FanPosition.Top, 0),
            ["demo:fan-gpu"] = new(FanPosition.GraphicsCard, 0),
        });

    private static readonly CurrentSnapshotMessage.BackendDto[] TowerBackends =
    [
        new("demo", ProbeResultDto.Supported, "Made-up hardware for --demo, with every kind of fan control."),
        new("lhm", ProbeResultDto.Unsupported, "LibreHardwareMonitor isn't opened in demo mode."),
    ];

    private static readonly (string Id, string Name)[] Profiles =
    [
        ("demo:profile/quiet", "Quiet"),
        ("demo:profile/balanced", "Balanced"),
        ("demo:profile/performance", "Performance"),
    ];

    private readonly object _gate = new();

    // Insertion order is list order, as in the service.
    private readonly List<(string Id, FanCurve Curve)> _curves =
    [
        ("6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c01", new("CPU", "demo:temp-cpu", (string[])["demo:fan-1", "demo:fan-2", "demo:fan-4"], CurvePresets.Default.Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
        ("0d4b8e7f-2f13-4c55-8a9e-6b1f8d2e7c02", new("Graphics card", "demo:temp-gpu", (string[])["demo:fan-gpu"], CurvePresets.All[0].Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
        ("9a7c1e35-7b2d-4f08-b6c4-3e5d2a1f9c03", new("Exhaust", "demo:temp-board", (string[])["demo:fan-3"], CurvePresets.All[0].Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
    ];

    private readonly HashSet<string> _autoFanIds = ["demo:fan-2"];

    /// <summary>The fans reported, under the gate: a laptop's fan shows up once its control is accepted.</summary>
    private readonly List<(string Id, string Hardware, HardwareKindDto Kind, string Name, FanControlDto? Control, float MaxRpm)> _fans;

    private readonly (string Id, string Hardware, HardwareKindDto Kind, string Name, float BaseTemperatureC)[] _sensors;

    private CurrentSnapshotMessage.BackendDto[] _backends;

    /// <param name="laptop">A laptop whose fan nothing controls yet, in place of the tower with every kind of control.</param>
    /// <param name="noCurves">Start with no curves, as on a first run; the laptop always does.</param>
    public DemoDaemonClient(bool laptop = false, bool noCurves = false)
    {
        IsLaptop = laptop;
        _fans = laptop ? [] : [.. TowerFans];
        _sensors = laptop ? LaptopSensors : TowerSensors;
        _backends = laptop ? LaptopBackends : TowerBackends;
        if (laptop || noCurves)
        {
            _curves.Clear();
            _autoFanIds.Clear();
        }
    }

    /// <summary>True for the laptop, whose snapshots say what looking for its fan's control is doing.</summary>
    public bool IsLaptop { get; }

    private string _activeProfileId = "demo:profile/balanced";

    private string? _identifiedFanId;
    private long _identifiedAt;

    /// <summary>The updater, which the demo has only to show what updating looks like.</summary>
    private UpdateStatusDto? _update = DebugSnapshot.Update;

    /// <summary>Each fan's speed in the last snapshot: a fan takes a while to reach a new one.</summary>
    private readonly Dictionary<string, double> _rpms = [];
    private long _rpmsAt;

    /// <summary>The temperature each curve's speed was set at, which its hysteresis is measured from.</summary>
    private readonly Dictionary<string, float> _heldAt = [];

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Snapshot());

    public Task<string> GetDiagnosticsAsync(CancellationToken cancellationToken) =>
        Task.FromResult("The hardware is made up, for --demo.");

    public async Task<CurrentSnapshotMessage> SaveCurveAsync(SaveFanCurveMessage message, CancellationToken cancellationToken)
    {
        var curveId = message.CurveId;
        var curve = new FanCurve(
            message.Name,
            message.SensorId,
            message.FanIds,
            message.Points.Select(CurvePoint.FromDto).ToArray(),
            message.TemperatureHysteresisC,
            message.ProbeIntervalMs);

        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        if (curve.FanIds.FirstOrDefault(id => !FansNow().Any(fan => fan.Id == id && fan.Control is not null)) is { } stuck)
        {
            throw new DaemonException($"Fan '{stuck}' does not support speed updates.");
        }

        if (curve.FanIds.Contains("demo:fan-gpu") && curve.SensorId != FirmwareCurveSensorId)
        {
            throw new DaemonException($"The firmware of fan 'demo:fan-gpu' reads '{FirmwareCurveSensorId}'; its curve must too.");
        }

        lock (_gate)
        {
            // A fan follows one curve: take this curve's fans out of the others.
            for (var i = 0; i < _curves.Count; i++)
            {
                var (id, other) = _curves[i];
                if (id != curveId && other.FanIds.Any(curve.FanIds.Contains))
                {
                    _curves[i] = (id, other with { FanIds = other.FanIds.Where(fan => !curve.FanIds.Contains(fan)).ToArray() });
                }
            }

            // A saved curve starts over: its next reading sets the speed.
            _heldAt.Remove(curveId);

            var index = _curves.FindIndex(entry => entry.Id == curveId);
            if (index >= 0) _curves[index] = (curveId, curve);
            else _curves.Add((curveId, curve));
        }

        return Snapshot();
    }

    public async Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        lock (_gate) _curves.RemoveAll(entry => entry.Id == curveId);
        return Snapshot();
    }

    public async Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        if (!FansNow().Any(fan => fan.Id == fanId && fan.Control is not null))
        {
            throw new DaemonException($"Fan '{fanId}' can only be monitored.");
        }

        lock (_gate)
        {
            if (mode == FanModeDto.Auto) _autoFanIds.Add(fanId);
            else _autoFanIds.Remove(fanId);
        }

        return Snapshot();
    }

    public async Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        if (!Profiles.Any(profile => profile.Id == profileId))
        {
            throw new DaemonException($"No thermal profile has the id '{profileId}'.");
        }

        lock (_gate) _activeProfileId = profileId;
        return Snapshot();
    }

    public async Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken)
    {
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        if (fanId is not null && !FansNow().Any(fan => fan.Id == fanId && fan.Control is not null))
        {
            throw new DaemonException($"Fan '{fanId}' can only be monitored.");
        }

        lock (_gate)
        {
            _identifiedFanId = fanId;
            _identifiedAt = Environment.TickCount64;
            if (fanId is not null) EndCheckUnderGate();
        }

        return Snapshot();
    }

    public Task<CurrentSnapshotMessage> CheckForUpdatesAsync(CancellationToken cancellationToken) =>
        UpdateAsync(status => status with { LastChecked = DateTimeOffset.Now, CheckError = null }, cancellationToken);

    /// <summary>Downloads a bit more with each snapshot, and in the end closes the app, which nothing opens again.</summary>
    public Task<CurrentSnapshotMessage> InstallUpdateAsync(CancellationToken cancellationToken) =>
        UpdateAsync(status => status with { Phase = UpdatePhaseDto.Downloading, Percent = 0, InstallError = null, JustUpdated = false }, cancellationToken);

    public Task<CurrentSnapshotMessage> SetUpdateChecksAsync(bool automatic, CancellationToken cancellationToken) =>
        UpdateAsync(status => status with { AutomaticChecks = automatic }, cancellationToken);

    private async Task<CurrentSnapshotMessage> UpdateAsync(Func<UpdateStatusDto, UpdateStatusDto> change, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _update = change(_update ?? throw new DaemonException("This version of TinyFanControl doesn't update itself."));
        }

        return Snapshot();
    }

    /// <summary>The temperature the curve's speed is set at after a reading, held within its hysteresis as in the service.</summary>
    private float HoldUnderGate(string curveId, FanCurve curve, float temperatureC)
    {
        if (!_heldAt.TryGetValue(curveId, out var heldAt) || Math.Abs(temperatureC - heldAt) >= curve.HysteresisC)
        {
            _heldAt[curveId] = heldAt = temperatureC;
        }

        return heldAt;
    }

    private CurrentSnapshotMessage Snapshot()
    {
        var seconds = Environment.TickCount64 / 1000.0;
        var temperatures = _sensors.Select((_, i) => TemperatureAt(i, seconds)).ToArray();

        // Like the service, the last 30 s only for what the curves read.
        HashSet<string> boundIds;
        lock (_gate) boundIds = [.. _curves.SelectMany(entry => entry.Curve.FanIds.Append(entry.Curve.SensorId))];

        var sensors = _sensors
            .Select((sensor, i) => new CurrentSnapshotMessage.TemperatureSensorDto(
                sensor.Id,
                $"{sensor.Hardware} - {sensor.Name}",
                sensor.Hardware,
                sensor.Kind,
                temperatures[i],
                boundIds.Contains(sensor.Id) ? Recent(seconds, at => TemperatureAt(i, at)) : []))
            .ToArray();

        var curves = new List<CurrentSnapshotMessage.FanCurveDto>();
        var curveByFan = new Dictionary<string, (FanCurve Curve, float Percentage)>();
        HashSet<string> autoFanIds;
        string activeProfileId;
        string? identifiedFanId;
        HeaderCheckDto headerCheck;
        string? checkingFanId;

        lock (_gate)
        {
            foreach (var (id, curve) in _curves)
            {
                var sensorIndex = Array.FindIndex(_sensors, sensor => sensor.Id == curve.SensorId);
                float? heldAt = sensorIndex >= 0 ? HoldUnderGate(id, curve, temperatures[sensorIndex]) : null;
                var percentage = heldAt is { } held ? (float)CurveMath.Evaluate(curve.Points, held) : UnmanagedPercentage;
                foreach (var fanId in curve.FanIds) curveByFan[fanId] = (curve, percentage);

                curves.Add(new CurrentSnapshotMessage.FanCurveDto(
                    id,
                    curve.Name,
                    curve.SensorId,
                    curve.FanIds.ToArray(),
                    curve.HysteresisC,
                    curve.ProbeIntervalMs,
                    percentage,
                    heldAt,
                    curve.Points.Select(point => point.ToDto()).ToArray()));
            }

            autoFanIds = [.. _autoFanIds];
            activeProfileId = _activeProfileId;

            if (Environment.TickCount64 - _identifiedAt >= IdentifyLimitMs) _identifiedFanId = null;
            identifiedFanId = _identifiedFanId;
            headerCheck = HeaderCheckUnderGate();
            checkingFanId = CheckingFanUnderGate();
        }

        var fans = FansNow().Select(fan =>
        {
            var driven = fan.Control is not null && !autoFanIds.Contains(fan.Id) && curveByFan.ContainsKey(fan.Id);
            var (curve, percentage) = driven ? curveByFan[fan.Id] : ((FanCurve?)null, UnmanagedPercentage);
            float? applied = null;
            int? level = null;
            int[]? table = null;

            if (driven)
            {
                switch (fan.Control!.Kind)
                {
                    case ControlKindDto.Duty:
                        applied = percentage;
                        break;
                    case ControlKindDto.Boost:
                        applied = Math.Clamp(percentage, 0f, fan.Control.MaxPercent);
                        percentage = RunningPercentage(fan.Control, percentage);
                        break;
                    case ControlKindDto.Levels:
                        level = CurveMath.LevelFor(fan.Control.Levels, percentage);
                        applied = percentage = RunningPercentage(fan.Control, percentage);
                        break;
                    case ControlKindDto.FirmwareCurve:
                        table = CurveMath.Resample(curve!.Points, fan.Control);
                        break;
                }
            }

            if (fan.Id == identifiedFanId || fan.Id == checkingFanId) percentage = 100f;

            var rpm = SpinToward(fan.Id, percentage < StopsBelow.GetValueOrDefault(fan.Id) ? 0f : fan.MaxRpm * percentage / 100f);
            var recent = boundIds.Contains(fan.Id) ? Recent(seconds, at => RpmAt(fan, driven ? curve : null, at, seconds, rpm)) : [];

            return new CurrentSnapshotMessage.FanDeviceDto(
                fan.Id,
                $"{fan.Hardware} - {fan.Name}",
                fan.Hardware,
                fan.Kind,
                fan.Control,
                autoFanIds.Contains(fan.Id) ? FanModeDto.Auto : FanModeDto.Curve,
                rpm,
                applied,
                level,
                table,
                null, // the demo's fans run every duty they are set to
                recent);
        }).ToArray();

        UpdateStatusDto? update;
        DiscoveryDto? discovery;
        CurrentSnapshotMessage.BackendDto[] backends;
        lock (_gate)
        {
            _rpmsAt = Environment.TickCount64;

            if (_update is { Phase: UpdatePhaseDto.Downloading, Percent: var percent })
            {
                _update = percent < 100 ? _update with { Percent = percent + 10 } : _update with { Phase = UpdatePhaseDto.Installing };
            }

            update = _update;
            discovery = DiscoveryUnderGate();
            backends = _backends;
        }

        var profiles = Profiles
            .Select(profile => new CurrentSnapshotMessage.ThermalProfileDto(profile.Id, profile.Name, profile.Id == activeProfileId))
            .ToArray();

        return new CurrentSnapshotMessage(backends, sensors, curves, fans, profiles, identifiedFanId, update, discovery, headerCheck);
    }

    /// <summary>
    /// A sensor's reading at a moment: a slow drift so the chart's live marker visibly moves, a quicker wobble, and
    /// for the CPU a load that comes and goes about once a minute.
    /// </summary>
    private float TemperatureAt(int sensorIndex, double seconds)
    {
        var drift = 6 * Math.Sin((seconds / 8) + (sensorIndex * 2));
        var wobble = 0.8 * Math.Sin((seconds * 1.3) + sensorIndex);
        var load = _sensors[sensorIndex].Kind == HardwareKindDto.Cpu ? 14 * Math.Max(0, Math.Sin(seconds / 10)) : 0;
        return _sensors[sensorIndex].BaseTemperatureC + (float)(drift + wobble + load);
    }

    /// <summary>
    /// How fast a fan driven by a curve runs, in percent, given what the curve gives: a boost adds to what the
    /// firmware runs, levels snap to the nearest one.
    /// </summary>
    private static float RunningPercentage(FanControlDto control, float given) => control.Kind switch
    {
        ControlKindDto.Boost => Math.Min(100f, UnmanagedPercentage + Math.Clamp(given, 0f, control.MaxPercent)),
        ControlKindDto.Levels => control.Levels[CurveMath.LevelFor(control.Levels, given)].Percent,
        _ => given,
    };

    /// <summary>The last 30 s of a reading, one sample a service tick, ending now.</summary>
    private static float?[] Recent(double seconds, Func<double, float> at)
    {
        const int Length = CurrentSnapshotMessage.HistoryLength;
        const double Interval = CurrentSnapshotMessage.HistoryIntervalMs / 1000.0;
        var recent = new float?[Length];
        for (var i = 0; i < Length; i++)
        {
            recent[i] = at(seconds - ((Length - 1 - i) * Interval));
        }

        return recent;
    }

    /// <summary>
    /// What a fan turned at a moment: now, what it reports; before, what its curve gave at that moment's reading, with
    /// a little of the jitter a tachometer has. Hysteresis and spin-up are left out.
    /// </summary>
    private float RpmAt(
        (string Id, string Hardware, HardwareKindDto Kind, string Name, FanControlDto? Control, float MaxRpm) fan,
        FanCurve? curve,
        double at,
        double now,
        float rpmNow)
    {
        if (at >= now) return rpmNow;

        var percentage = UnmanagedPercentage;
        var sensorIndex = curve is null ? -1 : Array.FindIndex(_sensors, sensor => sensor.Id == curve.SensorId);
        if (curve is not null && sensorIndex >= 0 && fan.Control is { } control)
        {
            percentage = RunningPercentage(control, (float)CurveMath.Evaluate(curve.Points, TemperatureAt(sensorIndex, at)));
        }

        if (percentage < StopsBelow.GetValueOrDefault(fan.Id)) return 0f;

        var jitter = 1 + (0.015 * Math.Sin(at * 7.1));
        return (float)(fan.MaxRpm * percentage / 100 * jitter);
    }

    private (string Id, string Hardware, HardwareKindDto Kind, string Name, FanControlDto? Control, float MaxRpm)[] FansNow()
    {
        lock (_gate) return [.. _fans];
    }

    /// <summary>The fan's speed now, some of the way from the last snapshot's to <paramref name="rpm"/>.</summary>
    private float SpinToward(string fanId, float rpm)
    {
        lock (_gate)
        {
            var seconds = (Environment.TickCount64 - _rpmsAt) / 1000d;
            var last = _rpms.GetValueOrDefault(fanId, rpm);
            return (float)(_rpms[fanId] = rpm + ((last - rpm) * Math.Exp(-seconds / SpinUpSeconds)));
        }
    }
}
