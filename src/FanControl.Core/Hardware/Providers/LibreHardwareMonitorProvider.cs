using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using LibreHardwareMonitor.Hardware;
using System.Linq;

namespace FanControl.Core.Hardware.Providers;

public class LibreHardwareMonitorProvider : IHardwareProvider, IDisposable
{
    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();

    public string Name => "LibreHardwareMonitor";

    public LibreHardwareMonitorProvider()
    {
        _computer = new Computer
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

        _computer.Open();
        _computer.Accept(_visitor);
    }

    public Task<IReadOnlyCollection<FanDevice>> GetFansAsync()
    {
        var fanDevices = _visitor.FanSensors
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
                            return Task.FromCanceled<float>(cancellationToken);

                        snapshot.Hardware.Update();
                        return Task.FromResult(snapshot.Sensor.Value ?? 0);
                    }
                };
            })
            .ToList();

        return Task.FromResult<IReadOnlyCollection<FanDevice>>(fanDevices);
    }

    public Task<IReadOnlyCollection<FanController>> GetFanControllersAsync()
    {
        var fanControllers = _visitor.ControlSensors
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
        var temperatureSensors = _visitor.TemperatureSensors
            .Select(snapshot => new TemperatureSensor($"{snapshot.Sensor.Identifier}")
            {
                Name = $"{snapshot.Hardware.Name} - {snapshot.Sensor.Name}",
                RefreshHandler = cancellationToken =>
                {
                    if (cancellationToken.IsCancellationRequested)
                        return Task.FromCanceled<float>(cancellationToken);

                    snapshot.Hardware.Update();
                    return Task.FromResult(snapshot.Sensor.Value ?? 0);
                }
            })
            .ToList();

        return Task.FromResult<IReadOnlyCollection<TemperatureSensor>>(temperatureSensors);
    }

    public void Dispose()
    {
        _computer?.Close();
    }
}

internal class UpdateVisitor : IVisitor
{
    private readonly Dictionary<string, HardwareSensorSnapshot> _fanSensors = new();
    private readonly Dictionary<string, HardwareSensorSnapshot> _temperatureSensors = new();
    private readonly Dictionary<string, HardwareSensorSnapshot> _controlSensors = new();

    public IReadOnlyCollection<HardwareSensorSnapshot> FanSensors => _fanSensors.Values;
    public IReadOnlyCollection<HardwareSensorSnapshot> TemperatureSensors => _temperatureSensors.Values;
    public IReadOnlyCollection<HardwareSensorSnapshot> ControlSensors => _controlSensors.Values;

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
            _fanSensors.TryAdd(key, snapshot);
        }
        else if (sensor.SensorType == SensorType.Temperature)
        {
            _temperatureSensors.TryAdd(key, snapshot);
        }
        else if (sensor.SensorType == SensorType.Control)
        {
            _controlSensors.TryAdd(key, snapshot);
        }
    }

    public void VisitParameter(IParameter parameter) { }
}

internal sealed record HardwareSensorSnapshot(IHardware Hardware, ISensor Sensor);
