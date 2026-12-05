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

    private static readonly (string Id, string Name, bool IsControllable, float MaxRpm)[] Fans =
    [
        ("demo-fan-cpu", "CPU Fan", true, 2200f),
        ("demo-fan-front", "Front Intake", true, 1600f),
        ("demo-fan-rear", "Rear Exhaust", true, 1500f),
        ("demo-fan-psu", "PSU Fan", false, 1200f),
    ];

    private static readonly (string Id, string Name, float BaseTemperatureC)[] Sensors =
    [
        ("demo-temp-cpu", "CPU Package", 52f),
        ("demo-temp-gpu", "GPU Core", 58f),
        ("demo-temp-board", "Mainboard", 36f),
    ];

    private readonly object _gate = new();
    private readonly Dictionary<string, FanCurve> _curves = new(StringComparer.Ordinal)
    {
        ["demo-fan-cpu"] = new("demo-temp-cpu", CurvePresets.Default.Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs),
        ["demo-fan-front"] = new("demo-temp-gpu", CurvePresets.All[0].Points, FanCurve.DefaultHysteresisC, FanCurve.DefaultProbeIntervalMs),
    };

    public Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Snapshot());

    public async Task<CurrentSnapshotMessage> AttachCurveAsync(string fanId, FanCurve curve, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        if (!Fans.Any(fan => fan.Id == fanId && fan.IsControllable))
        {
            throw new InvalidOperationException("This fan does not support speed updates.");
        }

        lock (_gate) _curves[fanId] = curve;
        return Snapshot();
    }

    public async Task<CurrentSnapshotMessage> DetachCurveAsync(string fanId, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        lock (_gate) _curves.Remove(fanId);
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
                sensor.Id, sensor.Name, temperatures[i], FanCurve.DefaultProbeIntervalMs))
            .ToArray();

        var curves = new List<CurrentSnapshotMessage.FanCurveDto>();
        var fans = new List<CurrentSnapshotMessage.FanDeviceDto>();

        lock (_gate)
        {
            foreach (var fan in Fans)
            {
                var percentage = UnmanagedPercentage;
                if (_curves.TryGetValue(fan.Id, out var curve))
                {
                    var sensorIndex = Array.FindIndex(Sensors, sensor => sensor.Id == curve.SensorId);
                    if (sensorIndex >= 0)
                    {
                        percentage = (float)CurveMath.Evaluate(curve.Points, temperatures[sensorIndex]);
                    }

                    curves.Add(new CurrentSnapshotMessage.FanCurveDto(
                        $"{fan.Id}-curve",
                        fan.Id,
                        curve.SensorId,
                        curve.HysteresisC,
                        curve.ProbeIntervalMs,
                        percentage,
                        curve.Points
                            .Select(point => new CurrentSnapshotMessage.CurvePointDto((float)point.TemperatureC, point.Percentage))
                            .ToArray()));
                }

                fans.Add(new CurrentSnapshotMessage.FanDeviceDto(
                    fan.Id, fan.Name, null, null, fan.IsControllable, fan.MaxRpm * percentage / 100f));
            }
        }

        return new CurrentSnapshotMessage(sensors, curves, fans);
    }
}
