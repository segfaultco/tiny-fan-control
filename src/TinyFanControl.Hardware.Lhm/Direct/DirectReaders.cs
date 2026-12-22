using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Cpu;
using Microsoft.Extensions.Logging;

namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>Opens the <see cref="IDirectReader"/> of a chip, and tries it against LibreHardwareMonitor.</summary>
internal static class DirectReaders
{
    /// <summary>How far a reading may be from LibreHardwareMonitor's, in °C: a core cools that much between two reads.</summary>
    internal const float Tolerance = 10f;

    /// <summary>
    /// How often a reader is compared. Not to get past a failure: a CPU that is busy with Windows starting jumps by more than
    /// the tolerance, and one bad moment would cost every tick until the next start.
    /// </summary>
    private const int Attempts = 3;

    /// <summary>Opens a reader for a chip that is the machine's only one of its kind, or gives <see langword="null"/>.</summary>
    public static IDirectReader? TryOpen(IHardware hardware) => hardware switch
    {
        GenericCpu { CpuId: [[{ Vendor: Vendor.Intel }, ..], ..] } cpu => TryOpenIntel(cpu),
        GenericCpu { CpuId: [[{ Vendor: Vendor.AMD, Family: 0x17 or 0x19 or 0x1A }, ..], ..] } cpu => TryOpenZen(cpu),
        { HardwareType: HardwareType.GpuNvidia } => NvidiaGpuTemperature.TryOpen(hardware.Sensors),
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="reader"/> reads what LibreHardwareMonitor does, which gives a curve something to trust on a
    /// chip nobody tried it on.
    /// </summary>
    /// <param name="reader">The reader of <paramref name="hardware"/>, which was updated just before.</param>
    public static bool Agrees(IDirectReader reader, IHardware hardware, ILogger logger)
    {
        DirectReading? wrong = null;
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var before = reader.Readings.Select(reading => reading.Sensor.Value).ToArray();
            foreach (var reading in reader.Readings)
                reading.IsDue = true;

            // The chip was just updated: another update, which is slow, only helps when the temperature has moved since.
            reader.Read();
            if (reader.Readings.Where((reading, index) => !IsBetween(reading.Value, before[index], before[index])).FirstOrDefault() is null)
                return true;

            hardware.Update();
            wrong = reader.Readings.Where((reading, index) => !IsBetween(reading.Value, before[index], reading.Sensor.Value)).FirstOrDefault();
            if (wrong is null)
                return true;
        }

        logger.LogWarning(
            "{Sensor} of {Hardware} reads {Direct} °C directly but {Expected} °C through LibreHardwareMonitor, which is used instead.",
            wrong!.Sensor.Name,
            hardware.Name,
            wrong.Value,
            wrong.Sensor.Value);
        return false;
    }

    private static bool IsBetween(float? value, float? before, float? after) => (value, before, after) switch
    {
        ({ } reading, { } first, { } second) => reading >= Math.Min(first, second) - Tolerance && reading <= Math.Max(first, second) + Tolerance,
        (null, _, _) => before is null || after is null,
        _ => false,
    };

    private static IDirectReader? TryOpenIntel(GenericCpu cpu)
    {
        if (PawnIoCpuRegisters.TryOpenIntel() is not { } registers)
            return null;

        return Keep(IntelCpuTemperatures.TryCreate(cpu.Sensors, [.. cpu.CpuId.Select(core => core[0].Affinity)], registers), registers);
    }

    private static IDirectReader? TryOpenZen(GenericCpu cpu)
    {
        if (PawnIoCpuRegisters.TryOpenZen() is not { } registers)
            return null;

        return Keep(AmdCpuTemperatures.TryCreate(cpu.Sensors, cpu.CpuId[0][0].Model, registers), registers);
    }

    private static IDirectReader? Keep(IDirectReader? reader, IDisposable registers)
    {
        if (reader is null)
            registers.Dispose();

        return reader;
    }
}
