using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>Reads a processor's registers.</summary>
internal interface IMsrReader : IDisposable
{
    /// <summary>Reads a register, on <paramref name="core"/> or, without one, wherever the thread runs.</summary>
    /// <returns>The register, or <see langword="null"/> when it can't be read.</returns>
    ulong? Read(uint register, GroupAffinity? core);
}

/// <summary>An Intel CPU's temperatures from its thermal status registers: see <c>.issue/hw/cpu-temperatures.md</c>.</summary>
/// <remarks>
/// A core's register only reads on that core, so each costs a move of the thread, which wakes the core. The package's
/// reads anywhere. LibreHardwareMonitor moves three times a core, and sleeps once a core in between.
/// </remarks>
internal sealed class IntelCpuTemperatures : IDirectReader
{
    internal const uint CoreThermalStatus = 0x19C;
    internal const uint PackageThermalStatus = 0x1B1;

    private const ulong IsValid = 1UL << 31;

    private readonly IMsrReader registers;
    private readonly GroupAffinity[] cores;
    private readonly Diode[] coreDiodes;
    private readonly Diode? package;
    private readonly PartsSummary summary;

    /// <summary>A temperature a register tells as degrees below the one the CPU throttles at.</summary>
    private sealed record Diode(DirectReading Reading, float TjMax, float Slope)
    {
        public float? Decode(ulong? status) => status is { } value && (value & IsValid) != 0
            ? TjMax - Slope * ((value >> 16) & 0x7F)
            : null;
    }

    private IntelCpuTemperatures(IMsrReader registers, GroupAffinity[] cores, Diode[] coreDiodes, Diode? package, DirectReading? hottest, DirectReading? average)
    {
        this.registers = registers;
        this.cores = cores;
        this.coreDiodes = coreDiodes;
        this.package = package;
        DirectReading[] coreReadings = [.. coreDiodes.Select(diode => diode.Reading)];
        summary = new PartsSummary(coreReadings, hottest, average);
        Readings = [.. summary.Readings, .. coreReadings, .. package is null ? [] : new[] { package.Reading }];
    }

    public DirectReading[] Readings { get; }

    /// <param name="sensors">LibreHardwareMonitor's sensors of the CPU.</param>
    /// <param name="cores">A thread of each core, in LibreHardwareMonitor's order, which is its core sensors' too.</param>
    /// <returns>The reader, or <see langword="null"/> when the sensors aren't the ones expected.</returns>
    public static IntelCpuTemperatures? TryCreate(IEnumerable<ISensor> sensors, GroupAffinity[] cores, IMsrReader registers)
    {
        DirectReading? hottest = null, average = null;
        Diode? package = null;
        var coreDiodes = new List<Diode>();
        foreach (var sensor in sensors.Where(sensor => sensor.SensorType == SensorType.Temperature).OrderBy(sensor => sensor.Index))
        {
            if (sensor.Name == "Core Max")
                hottest = new DirectReading(sensor);
            else if (sensor.Name == "Core Average")
                average = new DirectReading(sensor);
            else if (DiodeOf(sensor) is not { } diode)
                continue; // a distance to TjMax, which nothing here shows
            else if (sensor.Name == "CPU Package")
                package = diode;
            else
                coreDiodes.Add(diode);
        }

        return coreDiodes.Count == cores.Length ? new(registers, cores, [.. coreDiodes], package, hottest, average) : null;
    }

    public void Read()
    {
        var readsEveryCore = summary.IsDue;
        for (var i = 0; i < coreDiodes.Length; i++)
        {
            var diode = coreDiodes[i];
            if (readsEveryCore || diode.Reading.IsDue)
                diode.Reading.Value = diode.Decode(registers.Read(CoreThermalStatus, cores[i]));
        }

        if (readsEveryCore)
            summary.Update();

        if (package is { Reading.IsDue: true })
            package.Reading.Value = package.Decode(registers.Read(PackageThermalStatus, core: null));
    }

    public void Dispose() => registers.Dispose();

    /// <summary>The limits LibreHardwareMonitor read for a sensor when it opened the CPU; others have none.</summary>
    private static Diode? DiodeOf(ISensor sensor) =>
        sensor.Parameters is [{ } tjMax, { } slope] && tjMax.Name.StartsWith("TjMax", StringComparison.Ordinal)
            ? new Diode(new DirectReading(sensor), tjMax.Value, slope.Value)
            : null;
}
