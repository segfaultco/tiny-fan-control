using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>
/// In-memory stand-in for the service, used with <c>--demo</c> to work on the UI without the service or fan
/// hardware. Never used as a fallback: real launches show the service as unavailable instead of fake fans.
/// </summary>
public sealed class DemoDaemonClient : IDaemonClient
{
    private const float UnmanagedPercentage = 40f;
    private const string Board = "Nuvoton NCT6798D";
    private const string Cpu = "AMD Ryzen 7 7700X";
    private const string Gpu = "AMD Radeon RX 9070 XT";

    private static readonly (string Id, string Hardware, HardwareKindDto Kind, string Name, bool IsControllable, float MaxRpm)[] Fans =
    [
        ("demo-fan-1", Board, HardwareKindDto.Motherboard, "Fan #1", true, 2200f),
        ("demo-fan-2", Board, HardwareKindDto.Motherboard, "Fan #2", true, 1600f),
        ("demo-fan-3", Board, HardwareKindDto.Motherboard, "Fan #3", true, 1500f),
        ("demo-fan-4", Board, HardwareKindDto.Motherboard, "Fan #4", true, 1400f),
        ("demo-fan-5", Board, HardwareKindDto.Motherboard, "Fan #5", false, 1200f),
        ("demo-fan-gpu", Gpu, HardwareKindDto.Gpu, "Fan", true, 3000f),
    ];

    private static readonly (string Id, string Hardware, HardwareKindDto Kind, string Name, float BaseTemperatureC)[] Sensors =
    [
        ("demo-temp-cpu", Cpu, HardwareKindDto.Cpu, "Core (Tctl/Tdie)", 52f),
        ("demo-temp-gpu", Gpu, HardwareKindDto.Gpu, "GPU Core", 58f),
        ("demo-temp-gpu-hotspot", Gpu, HardwareKindDto.Gpu, "GPU Hot Spot", 66f),
        ("demo-temp-board", Board, HardwareKindDto.Motherboard, "Temperature #1", 36f),
    ];

    /// <summary>The demo machine as if the setup had run: a tower with every fan placed.</summary>
    public static MachineProfile Machine { get; } = new(
        MachineKind.Workstation,
        new Dictionary<string, FanPosition>(StringComparer.OrdinalIgnoreCase)
        {
            ["demo-fan-1"] = FanPosition.CpuCooler,
            ["demo-fan-2"] = FanPosition.Front,
            ["demo-fan-3"] = FanPosition.Front,
            ["demo-fan-4"] = FanPosition.Rear,
            ["demo-fan-5"] = FanPosition.Top,
            ["demo-fan-gpu"] = FanPosition.GraphicsCard,
        });

    private readonly object _gate = new();

    // Insertion order is list order, as in the service.
    private readonly List<(string Id, FanCurve Curve)> _curves =
    [
        ("6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c01", new("CPU", "demo-temp-cpu", (string[])["demo-fan-1", "demo-fan-2"], CurvePresets.Default.Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
        ("0d4b8e7f-2f13-4c55-8a9e-6b1f8d2e7c02", new("Graphics card", "demo-temp-gpu", (string[])["demo-fan-gpu"], CurvePresets.All[0].Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs)),
    ];

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Snapshot());

    public async Task<CurrentSnapshotMessage> SaveCurveAsync(string curveId, FanCurve curve, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        if (curve.FanIds.FirstOrDefault(id => !Fans.Any(fan => fan.Id == id && fan.IsControllable)) is { } stuck)
        {
            throw new InvalidOperationException($"Fan '{stuck}' does not support speed updates.");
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

    private CurrentSnapshotMessage Snapshot()
    {
        // Temperatures drift slowly so the live marker on the chart visibly moves.
        var seconds = Environment.TickCount64 / 1000.0;
        var temperatures = Sensors
            .Select((sensor, i) => sensor.BaseTemperatureC + (float)(6 * Math.Sin((seconds / 8) + (i * 2))))
            .ToArray();

        var sensors = Sensors
            .Select((sensor, i) => new CurrentSnapshotMessage.TemperatureSensorDto(
                sensor.Id, $"{sensor.Hardware} - {sensor.Name}", sensor.Hardware, sensor.Kind, temperatures[i], FanCurve.DefaultProbeIntervalMs))
            .ToArray();

        var curves = new List<CurrentSnapshotMessage.FanCurveDto>();
        var percentageByFan = new Dictionary<string, float>();

        lock (_gate)
        {
            foreach (var (id, curve) in _curves)
            {
                var sensorIndex = Array.FindIndex(Sensors, sensor => sensor.Id == curve.SensorId);
                var percentage = sensorIndex >= 0 ? (float)CurveMath.Evaluate(curve.Points, temperatures[sensorIndex]) : UnmanagedPercentage;
                foreach (var fanId in curve.FanIds) percentageByFan[fanId] = percentage;

                curves.Add(new CurrentSnapshotMessage.FanCurveDto(
                    id,
                    curve.Name,
                    curve.SensorId,
                    curve.FanIds.ToArray(),
                    curve.HysteresisC,
                    curve.ProbeIntervalMs,
                    percentage,
                    curve.Points.Select(point => point.ToDto()).ToArray()));
            }
        }

        var fans = Fans
            .Select(fan => new CurrentSnapshotMessage.FanDeviceDto(
                fan.Id,
                $"{fan.Hardware} - {fan.Name}",
                fan.Hardware,
                fan.Kind,
                null,
                null,
                fan.IsControllable,
                fan.MaxRpm * percentageByFan.GetValueOrDefault(fan.Id, UnmanagedPercentage) / 100f))
            .ToArray();

        return new CurrentSnapshotMessage(sensors, curves, fans);
    }
}
