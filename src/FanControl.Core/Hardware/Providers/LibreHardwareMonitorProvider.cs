using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using LibreHardwareMonitor.Hardware;
using System.Linq;

namespace FanControl.Core.Hardware.Providers;

public class LibreHardwareMonitorProvider : IHardwareProvider, IDisposable
{
    private Computer Computer { get; }
    private UpdateVisitor Visitor { get; } = new();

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
                                MinimumSpeed = null,
                                MaximumSpeed = null,
                                RefreshHandler = cancellationToken =>
                                                        {
                                                            if (cancellationToken.IsCancellationRequested)
                                                                return ValueTask.FromCanceled<float>(cancellationToken);

                                                            snapshot.Hardware.Update();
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

                                                        snapshot.Hardware.Update();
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
                            RefreshHandler = cancellationToken =>
                                                    {
                                                        if (cancellationToken.IsCancellationRequested)
                                                            return ValueTask.FromCanceled<float>(cancellationToken);

                                                        snapshot.Hardware.Update();
                                                        return ValueTask.FromResult(snapshot.Sensor.Value ?? 0);
                                                    }
                        })
                        .ToList();

        return Task.FromResult<IReadOnlyCollection<TemperatureSensor>>(temperatureSensors);
    }

    public void Dispose()
    {
        Computer?.Close();
    }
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
