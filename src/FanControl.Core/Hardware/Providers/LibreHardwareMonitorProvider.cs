using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using LibreHardwareMonitor.Hardware;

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
        return Task.FromResult(_visitor.Fans);
    }

    public Task<IReadOnlyCollection<TemperatureSensor>> GetTemperatureSensorsAsync()
    {
        return Task.FromResult(_visitor.TemperatureSensors);
    }

    public void Dispose()
    {
        _computer?.Close();
    }
}

internal class UpdateVisitor : IVisitor
{
    private readonly Dictionary<FanDevice, IHardware> _fans = new();
    private readonly Dictionary<TemperatureSensor, IHardware> _temperatureSensors = new();

    public IReadOnlyCollection<FanDevice> Fans => _fans.Keys;
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors => _temperatureSensors.Keys;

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

        if (sensor.SensorType == SensorType.Control)
        {
            Console.WriteLine($"Control: {sensor.Identifier} for {sensor.Name} - Value: {sensor.Value}");
        }

        if (sensor.SensorType == SensorType.Fan)
        {
            _fans.TryAdd(new FanDevice
            {
                Id = $"{sensor.Hardware.Identifier}.{sensor.Identifier}",
                Name = $"{sensor.Hardware.Name} - {sensor.Name}",
                CurrentSpeed = sensor.Value,
                IsControllable = !sensor.IsDefaultHidden,
            }, sensor.Hardware);
        }
        else if (sensor.SensorType == SensorType.Temperature)
        {
            _temperatureSensors.TryAdd(new TemperatureSensor
            {
                Id = $"{sensor.Hardware.Identifier}.{sensor.Identifier}",
                Name = $"{sensor.Hardware.Name} - {sensor.Name}",
                CurrentTemperature = sensor.Value,
            }, sensor.Hardware);
        }
    }

    public void VisitParameter(IParameter parameter) { }
}
