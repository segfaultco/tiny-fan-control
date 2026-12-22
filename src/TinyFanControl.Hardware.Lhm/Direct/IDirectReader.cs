using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>A sensor that <see cref="IDirectReader"/> reads, and what it read last.</summary>
internal sealed class DirectReading(ISensor sensor)
{
    public ISensor Sensor { get; } = sensor;

    /// <summary>Gets or sets whether the next read needs it.</summary>
    public bool IsDue { get; set; }

    /// <summary>Gets or sets the temperature, in °C, or <see langword="null"/> when the hardware gave none.</summary>
    public float? Value { get; set; }
}

/// <summary>
/// Reads temperatures of one chip itself. LibreHardwareMonitor can only update a whole chip, clocks, voltages, loads and
/// power included, which takes many times the CPU time and wakeups of the temperature a curve needs.
/// </summary>
internal interface IDirectReader : IDisposable
{
    /// <summary>Gets what it reads, always the same ones.</summary>
    DirectReading[] Readings { get; }

    /// <summary>Reads the <see cref="Readings"/> that are due. Allocates nothing.</summary>
    void Read();
}
