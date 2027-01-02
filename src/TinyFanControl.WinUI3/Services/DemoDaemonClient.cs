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

    private static readonly DemoFan[] TowerFans =
    [
        new("demo:fan-1", Board, HardwareKindDto.Motherboard, "Fan #1", Duty, 2200f),
        new("demo:fan-2", Board, HardwareKindDto.Motherboard, "Fan #2", Duty, 1600f),
        new("demo:fan-3", Board, HardwareKindDto.Motherboard, "Fan #3", Boost, 1500f),
        new("demo:fan-4", Board, HardwareKindDto.Motherboard, "Fan #4", Levels, 1400f),
        new("demo:fan-5", Board, HardwareKindDto.Motherboard, "Fan #5", null, 1200f),

        // Reads 0 RPM at the duty the firmware gives it.
        new("demo:fan-6", Board, HardwareKindDto.Motherboard, "Fan #6", Duty, 1300f, StopsBelow: 50f),

        // A header with nothing on it, which reads 0 RPM at any duty.
        new("demo:fan-7", Board, HardwareKindDto.Motherboard, "Fan #7", Duty, 0f),
        new("demo:fan-gpu", Gpu, HardwareKindDto.Gpu, "Fan", FirmwareCurve, 3000f),
    ];

    private static readonly DemoSensor[] TowerSensors =
    [
        new("demo:temp-cpu", Cpu, HardwareKindDto.Cpu, "Core (Tctl/Tdie)", 52f, Phase: 0),
        new("demo:temp-gpu", Gpu, HardwareKindDto.Gpu, "GPU Core", 58f, Phase: 1),
        new("demo:temp-gpu-hotspot", Gpu, HardwareKindDto.Gpu, "GPU Hot Spot", 66f, Phase: 2),
        new("demo:temp-board", Board, HardwareKindDto.Motherboard, "Temperature #1", 36f, Phase: 3),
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

    /// <summary>
    /// Taken once by every call, for all it does with the state after its delay. So a private method that touches the state
    /// runs under it, and never takes it itself.
    /// </summary>
    private readonly Lock _gate = new();

    // Insertion order is list order, as in the service.
    private readonly List<DemoCurve> _curves =
    [
        new("6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c01", new("CPU", "demo:temp-cpu", (string[])["demo:fan-1", "demo:fan-2", "demo:fan-4"], CurvePresets.Default.Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
        new("0d4b8e7f-2f13-4c55-8a9e-6b1f8d2e7c02", new("Graphics card", "demo:temp-gpu", (string[])["demo:fan-gpu"], CurvePresets.All[0].Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
        new("9a7c1e35-7b2d-4f08-b6c4-3e5d2a1f9c03", new("Exhaust", "demo:temp-board", (string[])["demo:fan-3"], CurvePresets.All[0].Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
    ];

    private readonly HashSet<string> _autoFanIds = ["demo:fan-2"];

    private readonly DemoServiceHost _host;
    private readonly bool _isLaptop;

    /// <summary>The fans reported: a laptop's fan shows up once its control is accepted.</summary>
    private readonly List<DemoFan> _fans;

    private readonly DemoSensor[] _sensors;

    private CurrentSnapshotMessage.BackendDto[] _backends;

    private string _activeProfileId = "demo:profile/balanced";

    private string? _identifiedFanId;
    private long _identifiedAt;

    /// <summary>The updater, which the demo has only to show what updating looks like.</summary>
    private UpdateStatusDto? _update = DebugSnapshot.Update;

    /// <summary>Each fan's speed in the last snapshot: a fan takes a while to reach a new one.</summary>
    private readonly Dictionary<string, double> _rpms = [];
    private long _rpmsAt;

    /// <param name="laptop">A laptop whose fan nothing controls yet, in place of the tower with every kind of control.</param>
    /// <param name="noCurves">Start with no curves, as on a first run; the laptop always does.</param>
    /// <param name="host">The made-up service behind it: with a problem, no snapshot can be had.</param>
    internal DemoDaemonClient(bool laptop, bool noCurves, DemoServiceHost host)
    {
        _host = host;
        _isLaptop = laptop;
        _fans = laptop ? [] : [.. TowerFans];
        _sensors = laptop ? LaptopSensors : TowerSensors;
        _backends = laptop ? LaptopBackends : TowerBackends;
        if (laptop || noCurves)
        {
            _curves.Clear();
            _autoFanIds.Clear();
        }
    }

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        if (_host.Problem is not null)
        {
            return Task.FromException<CurrentSnapshotMessage>(new DaemonException("The TinyFanControl service isn't answering. Make sure it is installed and running."));
        }

        lock (_gate) return Task.FromResult(Snapshot());
    }

    public Task<string> GetDiagnosticsAsync(CancellationToken cancellationToken) =>
        Task.FromResult("The hardware is made up, for --demo.");

    public Task<CurrentSnapshotMessage> SaveCurveAsync(SaveFanCurveMessage message, CancellationToken cancellationToken) => RunAsync(() =>
    {
        if (message.FanIds.FirstOrDefault(id => !IsControllable(id)) is { } stuck)
        {
            throw new DaemonException($"Fan '{stuck}' does not support speed updates.");
        }

        if (message.FanIds.Contains("demo:fan-gpu") && message.SensorId != FirmwareCurveSensorId)
        {
            throw new DaemonException($"The firmware of fan 'demo:fan-gpu' reads '{FirmwareCurveSensorId}'; its curve must too.");
        }

        // A saved curve starts over: its next reading sets the speed.
        var saved = new DemoCurve(message.CurveId, new FanCurve(
            message.Name,
            message.SensorId,
            message.FanIds,
            message.Points.Select(CurvePoint.FromDto).ToArray(),
            message.TemperatureHysteresisC,
            message.ProbeIntervalMs));

        // A fan that joins or leaves the curve is no longer on Auto. Before the loop, which empties the curve it replaces.
        var before = FanIdsOf(message.CurveId);
        _autoFanIds.RemoveWhere(id => before.Contains(id) != message.FanIds.Contains(id));

        // A fan follows one curve: take this curve's fans out of the others.
        foreach (var other in _curves)
        {
            other.Curve = other.Curve with { FanIds = other.Curve.FanIds.Where(id => !message.FanIds.Contains(id)).ToArray() };
        }

        var index = _curves.FindIndex(curve => curve.Id == saved.Id);
        if (index >= 0) _curves[index] = saved;
        else _curves.Add(saved);
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken) =>
        RunAsync(() =>
        {
            _autoFanIds.ExceptWith(FanIdsOf(curveId));
            _curves.RemoveAll(curve => curve.Id == curveId);
        }, cancellationToken);

    private IReadOnlyList<string> FanIdsOf(string curveId) => _curves.Find(curve => curve.Id == curveId)?.Curve.FanIds ?? [];

    public Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken) => RunAsync(() =>
    {
        if (!IsControllable(fanId)) throw new DaemonException($"Fan '{fanId}' can only be monitored.");

        if (mode == FanModeDto.Auto) _autoFanIds.Add(fanId);
        else _autoFanIds.Remove(fanId);
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken) => RunAsync(() =>
    {
        if (!Profiles.Any(profile => profile.Id == profileId)) throw new DaemonException($"No thermal profile has the id '{profileId}'.");

        _activeProfileId = profileId;
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken) => RunAsync(() =>
    {
        if (fanId is not null && !IsControllable(fanId)) throw new DaemonException($"Fan '{fanId}' can only be monitored.");

        _identifiedFanId = fanId;
        _identifiedAt = Environment.TickCount64;
        if (fanId is not null) EndHeaderCheck();
    }, cancellationToken, delayMs: 100);

    public Task<CurrentSnapshotMessage> CheckForUpdatesAsync(CancellationToken cancellationToken) =>
        UpdateAsync(status => status with { LastChecked = DateTimeOffset.Now, CheckError = null }, cancellationToken);

    /// <summary>Downloads a bit more with each snapshot, and in the end closes the app, which nothing opens again.</summary>
    public Task<CurrentSnapshotMessage> InstallUpdateAsync(CancellationToken cancellationToken) =>
        UpdateAsync(status => status with { Phase = UpdatePhaseDto.Downloading, Percent = 0, InstallError = null, JustUpdated = false }, cancellationToken);

    public Task<CurrentSnapshotMessage> SetUpdateChecksAsync(bool automatic, CancellationToken cancellationToken) =>
        UpdateAsync(status => status with { AutomaticChecks = automatic }, cancellationToken);

    private Task<CurrentSnapshotMessage> UpdateAsync(Func<UpdateStatusDto, UpdateStatusDto> change, CancellationToken cancellationToken) =>
        RunAsync(() => _update = change(_update ?? throw new DaemonException("This version of TinyFanControl doesn't update itself.")), cancellationToken);

    /// <summary>Does what a command asks after a moment, as the service takes one, and answers with what came of it.</summary>
    private async Task<CurrentSnapshotMessage> RunAsync(Action change, CancellationToken cancellationToken, int delayMs = 300)
    {
        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            MoveOn();
            change();
            return Snapshot();
        }
    }

    /// <summary>
    /// Brings what goes on by itself up to now. It goes by the clock, so a command can call it before its change and again
    /// for its answer. The download goes by the number of snapshots, so it isn't here.
    /// </summary>
    private void MoveOn()
    {
        if (Environment.TickCount64 - _identifiedAt >= IdentifyLimitMs) _identifiedFanId = null;
        MoveDiscoveryOn();
        MoveHeaderCheckOn();
    }

    private CurrentSnapshotMessage Snapshot()
    {
        MoveOn();
        if (_update is { Phase: UpdatePhaseDto.Downloading, Percent: var percent })
        {
            _update = percent < 100 ? _update with { Percent = percent + 10 } : _update with { Phase = UpdatePhaseDto.Installing };
        }

        var now = Environment.TickCount64;
        var seconds = now / 1000.0;
        foreach (var curve in _curves)
        {
            if (SensorOf(curve) is { } sensor) curve.Read(sensor.TemperatureAt(seconds));
        }

        // Like the service, the last 30 s only for what the curves read.
        HashSet<string> boundIds = [.. _curves.SelectMany(curve => curve.Curve.FanIds.Append(curve.Curve.SensorId))];
        var sensors = _sensors
            .Select(sensor =>
            {
                var temperature = sensor.TemperatureAt(seconds);
                return new CurrentSnapshotMessage.TemperatureSensorDto(
                    sensor.Id,
                    $"{sensor.Hardware} - {sensor.Name}",
                    sensor.Hardware,
                    sensor.Kind,
                    temperature,
                    boundIds.Contains(sensor.Id) ? Recent(seconds, temperature, sensor.TemperatureAt) : []);
            })
            .ToArray();
        var checkedFanId = CheckingFanId;
        var fans = _fans
            .Select(fan => Report(fan, now, atFullSpeed: fan.Id == _identifiedFanId || fan.Id == checkedFanId, hasHistory: boundIds.Contains(fan.Id)))
            .ToArray();
        _rpmsAt = now;

        var curves = _curves
            .Select(curve => new CurrentSnapshotMessage.FanCurveDto(
                curve.Id,
                curve.Curve.Name,
                curve.Curve.SensorId,
                curve.Curve.FanIds.ToArray(),
                curve.Curve.HysteresisC,
                curve.Curve.ProbeIntervalMs,
                curve.Percentage,
                curve.HeldAtC,
                curve.Curve.Points.Select(point => point.ToDto()).ToArray()))
            .ToArray();
        var profiles = Profiles
            .Select(profile => new CurrentSnapshotMessage.ThermalProfileDto(profile.Id, profile.Name, profile.Id == _activeProfileId))
            .ToArray();

        return new CurrentSnapshotMessage(_backends, sensors, curves, fans, profiles, _identifiedFanId, _update, _isLaptop ? _discovery : null, _headerCheck);
    }

    /// <summary>What a fan reports now, spun up or down since the last snapshot.</summary>
    private CurrentSnapshotMessage.FanDeviceDto Report(DemoFan fan, long now, bool atFullSpeed, bool hasHistory)
    {
        var isAuto = _autoFanIds.Contains(fan.Id);
        var curve = fan.Control is null || isAuto ? null : _curves.Find(curve => curve.Curve.FanIds.Contains(fan.Id));
        var percentage = UnmanagedPercentage;
        (float? Percentage, int? Level, int[]? Table) applied = default;
        if (curve is not null && fan.Control is { } control)
        {
            var given = curve.Percentage;
            percentage = RunningPercentage(control, given);
            applied = control.Kind switch
            {
                ControlKindDto.Duty => (given, null, null),
                ControlKindDto.Boost => (Math.Clamp(given, 0f, control.MaxPercent), null, null),
                ControlKindDto.Levels => (percentage, CurveMath.LevelFor(control.Levels, given), null),
                ControlKindDto.FirmwareCurve => (null, null, CurveMath.Resample(curve.Curve.Points, control)),
                _ => default,
            };
        }

        // Some of the way from the last snapshot's speed.
        var goal = fan.RpmAt(atFullSpeed ? 100f : percentage);
        var last = _rpms.GetValueOrDefault(fan.Id, goal);
        var rpm = (float)(_rpms[fan.Id] = goal + ((last - goal) * Math.Exp(-((now - _rpmsAt) / 1000d) / SpinUpSeconds)));

        return new CurrentSnapshotMessage.FanDeviceDto(
            fan.Id,
            $"{fan.Hardware} - {fan.Name}",
            fan.Hardware,
            fan.Kind,
            fan.Control,
            isAuto ? FanModeDto.Auto : FanModeDto.Curve,
            rpm,
            applied.Percentage,
            applied.Level,
            applied.Table,
            null, // the demo's fans run every duty they are set to
            hasHistory ? RecentRpm(fan, curve, now / 1000.0, rpm) : []);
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

    /// <summary>
    /// The last 30 s of a fan, ending with what it reports now. Before that, what its curve gave at each moment's reading,
    /// with a little of the jitter a tachometer has. Hysteresis and spin-up are left out.
    /// </summary>
    private float?[] RecentRpm(DemoFan fan, DemoCurve? curve, double seconds, float rpmNow)
    {
        var sensor = curve is null ? null : SensorOf(curve);
        return Recent(seconds, rpmNow, at =>
        {
            var percentage = curve is not null && sensor is not null && fan.Control is { } control
                ? RunningPercentage(control, curve.PercentageAt(sensor.TemperatureAt(at)))
                : UnmanagedPercentage;
            var jitter = 1 + (0.015 * Math.Sin(at * 7.1));
            return (float)(fan.RpmAt(percentage) * jitter);
        });
    }

    /// <summary>The last 30 s of a reading, one sample a service tick, ending with <paramref name="now"/>.</summary>
    private static float?[] Recent(double seconds, float now, Func<double, float> at)
    {
        const int Length = CurrentSnapshotMessage.HistoryLength;
        const double Interval = CurrentSnapshotMessage.HistoryIntervalMs / 1000.0;
        var recent = new float?[Length];
        for (var i = 0; i < Length - 1; i++)
        {
            recent[i] = at(seconds - ((Length - 1 - i) * Interval));
        }

        recent[^1] = now;
        return recent;
    }

    private bool IsControllable(string fanId) => _fans.Exists(fan => fan.Id == fanId && fan.Control is not null);

    private DemoSensor? SensorOf(DemoCurve curve) => Array.Find(_sensors, sensor => sensor.Id == curve.Curve.SensorId);

    /// <param name="StopsBelow">The duty, in percent, below which it stops, as many fans do to be quiet.</param>
    private sealed record DemoFan(
        string Id,
        string Hardware,
        HardwareKindDto Kind,
        string Name,
        FanControlDto? Control,
        float MaxRpm,
        float StopsBelow = 0f)
    {
        public float RpmAt(float percentage) => percentage < StopsBelow ? 0f : MaxRpm * percentage / 100f;
    }

    /// <param name="Phase">Sets its drift and wobble apart from the other sensors'.</param>
    private sealed record DemoSensor(string Id, string Hardware, HardwareKindDto Kind, string Name, float BaseTemperatureC, int Phase)
    {
        /// <summary>
        /// Its reading at a moment: a slow drift so the chart's live marker visibly moves, a quicker wobble, and for the CPU
        /// a load that comes and goes about once a minute.
        /// </summary>
        public float TemperatureAt(double seconds)
        {
            var drift = 6 * Math.Sin((seconds / 8) + (Phase * 2));
            var wobble = 0.8 * Math.Sin((seconds * 1.3) + Phase);
            var load = Kind == HardwareKindDto.Cpu ? 14 * Math.Max(0, Math.Sin(seconds / 10)) : 0;
            return BaseTemperatureC + (float)(drift + wobble + load);
        }
    }

    private sealed class DemoCurve(string id, FanCurve curve)
    {
        public string Id => id;

        public FanCurve Curve { get; set; } = curve;

        /// <summary>The temperature its speed was set at, which its hysteresis is measured from; null before its first reading.</summary>
        public float? HeldAtC { get; private set; }

        /// <summary>The speed it gives there, or an unmanaged fan's before its first reading.</summary>
        public float Percentage { get; private set; } = UnmanagedPercentage;

        /// <summary>The speed it gives at a reading, without its hysteresis.</summary>
        public float PercentageAt(float temperatureC) => (float)CurveMath.Evaluate(Curve.Points, temperatureC);

        /// <summary>Takes a reading, which sets the speed unless it is within the hysteresis, as in the service.</summary>
        public void Read(float temperatureC)
        {
            if (HeldAtC is { } heldAt && Math.Abs(temperatureC - heldAt) < Curve.HysteresisC) return;

            HeldAtC = temperatureC;
            Percentage = PercentageAt(temperatureC);
        }
    }
}
