using LibreHardwareMonitor.Hardware;
using TinyFanControl.Hardware.Lhm;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>
/// A desktop as LibreHardwareMonitor shows it: a motherboard whose Super I/O chip has a fan header with its PWM
/// output, a fan header without one, a PWM output without a fan, and a temperature; plus a CPU whose temperatures
/// include a core, that core's derived "Distance to TjMax", and "Core Max".
/// </summary>
internal sealed class FakeDesktop
{
    public FakeDesktop()
    {
        SuperIo = new FakeHardware(HardwareType.SuperIO, "Nuvoton NCT6798D", "lpc", "nct6798d", "0");
        Cpu = new FakeHardware(HardwareType.Cpu, "Intel Core i7", "intelcpu", "0");
        Motherboard = new FakeHardware(HardwareType.Motherboard, "ASUS PRIME", "motherboard").Add(SuperIo);

        Sensors =
        [
            SuperIo.AddSensor(SensorType.Fan, "fan", 0, 900f),
            SuperIo.AddSensor(SensorType.Control, "control", 0, 40f),
            SuperIo.AddSensor(SensorType.Fan, "fan", 1, 2400f),
            SuperIo.AddSensor(SensorType.Control, "control", 2, 0f),
            SuperIo.AddSensor(SensorType.Temperature, "temperature", 0, 35f),
            Cpu.AddSensor(SensorType.Temperature, "temperature", 0, 45f),
            Cpu.AddSensor(SensorType.Temperature, "temperature", 1, 45f, "CPU Core #1"),
            Cpu.AddSensor(SensorType.Temperature, "temperature", 2, 55f, "CPU Core #1 Distance to TjMax"),
            Cpu.AddSensor(SensorType.Temperature, "temperature", 3, 46f, "Core Max"),
        ];
    }

    public FakeHardware Motherboard { get; }

    public FakeHardware SuperIo { get; }

    public FakeHardware Cpu { get; }

    public IReadOnlyList<FakeSensor> Sensors { get; }

    public int Closes { get; private set; }

    /// <summary>Gets what the session logged about the chips it left out.</summary>
    public LogRecorder Log { get; } = new();

    public LhmBackend Backend => new(() => new LhmSession([Motherboard, Cpu], () => Closes++, _ => false, TimeProvider.System, Log));

    public IEnumerable<FakeHardware> Chips => [Motherboard, SuperIo, Cpu];

    public IEnumerable<FakeControl> Controls => Sensors.Select(sensor => sensor.Control).OfType<FakeControl>();
}
