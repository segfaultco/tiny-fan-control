using System.Diagnostics;
using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using LibreHardwareMonitor.Hardware;

namespace FanControl.Core.Hardware.Providers;

public class LibreHardwareMonitorProvider : IHardwareProvider, IDisposable
{
    /// <summary>Readings at most this old are reused. Well under the daemon tick (2 s), well over one tick's reads.</summary>
    internal static readonly TimeSpan UpdateCoalescingWindow = TimeSpan.FromMilliseconds(250);

    private Computer Computer { get; }
    private UpdateVisitor Visitor { get; } = new();
    private Dictionary<IHardware, long> LastUpdateTimestamps { get; } = new();

    public string Name => "LibreHardwareMonitor";

    public LibreHardwareMonitorProvider()
    {
        Computer = new Computer
        {
            IsMotherboardEnabled = true,
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = false,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsControllerEnabled = true,
            IsBatteryEnabled = false,
            IsPsuEnabled = false,
        };

        Computer.Open();
        Computer.Accept(Visitor);
    }

    public Task<IReadOnlyCollection<FanDevice>> GetFansAsync()
    {
        var fanDevices = Visitor.FanSensors
                        .Select(snapshot =>
                        {
                            return new FanDevice($"{snapshot.Sensor.Identifier}")
                            {
                                Name = $"{snapshot.Hardware.Name} - {snapshot.Sensor.Name}",
                                HardwareName = snapshot.Hardware.Name,
                                HardwareKind = KindOf(snapshot.Hardware),
                                MinimumSpeed = null,
                                MaximumSpeed = null,
                                RefreshHandler = cancellationToken =>
                                                        {
                                                            if (cancellationToken.IsCancellationRequested)
                                                                return ValueTask.FromCanceled<float>(cancellationToken);

                                                            UpdateHardware(snapshot.Hardware);
                                                            return ValueTask.FromResult(snapshot.Sensor.Value ?? 0);
                                                        }
                            };
                        })
                        .ToList();

        return Task.FromResult<IReadOnlyCollection<FanDevice>>(fanDevices);
    }

    public Task<IReadOnlyCollection<FanController>> GetFanControllersAsync()
    {
        var fanControllers = Visitor.ControlSensors
                        .Select(snapshot => new FanController($"{snapshot.Sensor.Identifier}")
                        {
                            Name = $"{snapshot.Hardware.Name} - {snapshot.Sensor.Name}",
                            UpdateSpeedHandler = (speed, cancellationToken) =>
                                                    {
                                                        if (cancellationToken.IsCancellationRequested)
                                                            return Task.FromCanceled(cancellationToken);

                                                        if (snapshot.Sensor.Control is null)
                                                            return Task.CompletedTask;

                                                        // No Update() first: writing the duty cycle needs no fresh readings.
                                                        snapshot.Sensor.Control.SetSoftware(speed);
                                                        return Task.CompletedTask;
                                                    }
                        })
                        .ToList();

        return Task.FromResult<IReadOnlyCollection<FanController>>(fanControllers);
    }

    public Task<IReadOnlyCollection<TemperatureSensor>> GetTemperatureSensorsAsync()
    {
        var temperatureSensors = Visitor.TemperatureSensors
                        .Select(snapshot => new TemperatureSensor($"{snapshot.Sensor.Identifier}")
                        {
                            Name = $"{snapshot.Hardware.Name} - {snapshot.Sensor.Name}",
                            HardwareName = snapshot.Hardware.Name,
                            HardwareKind = KindOf(snapshot.Hardware),
                            RefreshHandler = cancellationToken =>
                                                    {
                                                        if (cancellationToken.IsCancellationRequested)
                                                            return ValueTask.FromCanceled<float>(cancellationToken);

                                                        UpdateHardware(snapshot.Hardware);
                                                        return ValueTask.FromResult(snapshot.Sensor.Value ?? 0);
                                                    }
                        })
                        .ToList();

        return Task.FromResult<IReadOnlyCollection<TemperatureSensor>>(temperatureSensors);
    }

    /// <summary>
    /// Updates <paramref name="hardware"/> unless it was updated within <see cref="UpdateCoalescingWindow"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="IHardware.Update"/> re-reads every sensor on the chip (Super I/O port reads, per-core MSR reads,
    /// a GPU driver query), but each sensor's refresh handler used to call it. One daemon tick therefore re-read
    /// the same chip once per sensor. Coalescing keeps it to once per chip per tick.
    /// </remarks>
    private void UpdateHardware(IHardware hardware)
    {
        lock (LastUpdateTimestamps)
        {
            if (LastUpdateTimestamps.TryGetValue(hardware, out var last)
                && Stopwatch.GetElapsedTime(last) < UpdateCoalescingWindow)
            {
                return;
            }

            hardware.Update();

            // Measured from the end: a slow update must not leave the rest of the tick outside the window.
            LastUpdateTimestamps[hardware] = Stopwatch.GetTimestamp();
        }
    }

    public void Dispose()
    {
        Computer?.Close();
    }

    /// <summary>Fan headers sit on the Super I/O chip, a sub-device of the motherboard, so both count as motherboard.</summary>
    private static HardwareKind KindOf(IHardware hardware) => hardware.HardwareType switch
    {
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => HardwareKind.Motherboard,
        HardwareType.Cpu => HardwareKind.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => HardwareKind.Gpu,
        HardwareType.Cooler => HardwareKind.Cooler,
        HardwareType.Storage => HardwareKind.Storage,
        HardwareType.Memory => HardwareKind.Memory,
        _ => HardwareKind.Other,
    };
}

internal class UpdateVisitor : IVisitor
{
    private Dictionary<string, HardwareSensorSnapshot> FanSensorsById { get; } = new();
    private Dictionary<string, HardwareSensorSnapshot> TemperatureSensorsById { get; } = new();
    private Dictionary<string, HardwareSensorSnapshot> ControlSensorsById { get; } = new();

    public IReadOnlyCollection<HardwareSensorSnapshot> FanSensors => FanSensorsById.Values;
    public IReadOnlyCollection<HardwareSensorSnapshot> TemperatureSensors => TemperatureSensorsById.Values;
    public IReadOnlyCollection<HardwareSensorSnapshot> ControlSensors => ControlSensorsById.Values;

    public void VisitComputer(IComputer computer)
    {
        computer.Traverse(this);
    }

    public void VisitHardware(IHardware hardware)
    {
        hardware.Update();
        foreach (var subHardware in hardware.SubHardware)
        {
            subHardware.Accept(this);

            foreach (var sensor in subHardware.Sensors)
            {
                sensor.Accept(this);
            }
        }

        foreach (var sensor in hardware.Sensors)
        {
            sensor.Accept(this);
        }
    }

    public void VisitSensor(ISensor sensor)
    {
        var snapshot = new HardwareSensorSnapshot(sensor.Hardware, sensor);
        var key = $"{sensor.Identifier}";

        if (sensor.SensorType == SensorType.Fan)
        {
            FanSensorsById.TryAdd(key, snapshot);
        }
        else if (sensor.SensorType == SensorType.Temperature)
        {
            TemperatureSensorsById.TryAdd(key, snapshot);
        }
        else if (sensor.SensorType == SensorType.Control)
        {
            ControlSensorsById.TryAdd(key, snapshot);
        }
    }

    public void VisitParameter(IParameter parameter) { }
}

internal sealed record HardwareSensorSnapshot(IHardware Hardware, ISensor Sensor);
