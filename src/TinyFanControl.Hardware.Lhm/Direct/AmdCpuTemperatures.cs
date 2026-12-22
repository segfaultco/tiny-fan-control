using System.Globalization;
using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>Reads the registers on an AMD processor's system management network, whose address port programs share.</summary>
internal interface ISmnReader : IDisposable
{
    /// <summary>Takes the port, or gives up when another program holds it too long.</summary>
    bool TryEnter();

    void Exit();

    /// <summary>Reads a register, or gives <see langword="null"/> when it can't be read.</summary>
    uint? Read(uint address);
}

/// <summary>A Zen CPU's temperatures from its thermal registers: see <c>.issue/hw/cpu-temperatures.md</c>.</summary>
/// <remarks>
/// They read from any core, so the thread stays where it is. LibreHardwareMonitor also visits every thread of the CPU for
/// its clocks and power.
/// </remarks>
internal sealed class AmdCpuTemperatures : IDirectReader
{
    internal const uint ControlTemperature = 0x00059800;
    internal const uint FirstCcdTemperature = 0x00059954;
    internal const uint FirstCcdTemperatureZen4 = 0x00059B08;

    /// <summary>Set when the reading's range starts at -49 °C rather than 0.</summary>
    private const uint HasRangeOffset = 1 << 19;

    private readonly ISmnReader registers;
    private readonly (DirectReading Reading, float Offset)[] control;
    private readonly (DirectReading Reading, uint Address)[] ccds;
    private readonly PartsSummary summary;

    private AmdCpuTemperatures(ISmnReader registers, (DirectReading, float)[] control, (DirectReading Reading, uint)[] ccds, DirectReading? hottest, DirectReading? average)
    {
        this.registers = registers;
        this.control = control;
        this.ccds = ccds;
        DirectReading[] ccdReadings = [.. ccds.Select(entry => entry.Reading)];
        summary = new PartsSummary(ccdReadings, hottest, average);
        Readings = [.. control.Select(entry => entry.Item1), .. ccdReadings, .. summary.Readings];
    }

    public DirectReading[] Readings { get; }

    /// <param name="sensors">LibreHardwareMonitor's sensors of the CPU, updated once.</param>
    /// <param name="model">The CPU's model number, which tells where its CCDs' registers start.</param>
    /// <returns>
    /// The reader, or <see langword="null"/> when the sensors aren't the ones expected. A sensor of another name is left to
    /// LibreHardwareMonitor.
    /// </returns>
    public static AmdCpuTemperatures? TryCreate(IEnumerable<ISensor> sensors, uint model, ISmnReader registers)
    {
        var temperatures = sensors.Where(sensor => sensor.SensorType == SensorType.Temperature).ToDictionary(sensor => sensor.Name);

        // Some early Ryzens report a control temperature above the real one. LibreHardwareMonitor shows both, from one
        // read, so their difference is the offset.
        var control = new List<(DirectReading, float)>();
        if (temperatures.GetValueOrDefault("Core (Tctl/Tdie)") is { } both)
            control.Add((new DirectReading(both), 0f));
        if (temperatures.GetValueOrDefault("Core (Tctl)") is { } tctl)
        {
            control.Add((new DirectReading(tctl), 0f));
            if (temperatures.GetValueOrDefault("Core (Tdie)") is { } tdie && tdie.Value - tctl.Value is { } offset)
                control.Add((new DirectReading(tdie), offset));
        }

        if (control.Count == 0)
            return null;

        var firstCcd = model is 0x61 or 0x44 ? FirstCcdTemperatureZen4 : FirstCcdTemperature;
        var ccds = temperatures.Values
            .Select(sensor => (Sensor: sensor, Number: CcdNumberOf(sensor.Name)))
            .Where(ccd => ccd.Number > 0)
            .Select(ccd => (new DirectReading(ccd.Sensor), firstCcd + (uint)(ccd.Number - 1) * sizeof(uint)))
            .ToArray();

        return new(registers, [.. control], ccds, ReadingOf("CCDs Max (Tdie)"), ReadingOf("CCDs Average (Tdie)"));

        DirectReading? ReadingOf(string name) => temperatures.GetValueOrDefault(name) is { } sensor ? new DirectReading(sensor) : null;
    }

    public void Read()
    {
        if (!registers.TryEnter())
        {
            foreach (var reading in Readings)
            {
                if (reading.IsDue)
                    reading.Value = null;
            }

            return;
        }

        try
        {
            ReadControl();
            ReadCcds();
        }
        finally
        {
            registers.Exit();
        }
    }

    public void Dispose() => registers.Dispose();

    /// <summary>Decodes the control temperature: eighths of a degree in the top 11 bits.</summary>
    internal static float DecodeControl(uint value) => (value >> 21) * 0.125f - ((value & HasRangeOffset) != 0 ? 49f : 0f);

    /// <summary>Decodes a CCD's temperature: eighths of a degree from -305 °C, or nothing when it gives none.</summary>
    internal static float? DecodeCcd(uint value) => (value & 0xFFF) is > 0 and var raw && raw * 0.125f - 305f is < 125f and var temperature ? temperature : null;

    private void ReadControl()
    {
        var isDue = false;
        foreach (var (reading, _) in control)
            isDue |= reading.IsDue;

        if (!isDue)
            return;

        // A register that reads 0 wasn't read: the CPU isn't at exactly 0 °C.
        var value = registers.Read(ControlTemperature);
        foreach (var (reading, offset) in control)
            reading.Value = value is > 0 and var raw ? DecodeControl(raw) + offset : null;
    }

    private void ReadCcds()
    {
        var readsEveryCcd = summary.IsDue;
        foreach (var (reading, address) in ccds)
        {
            if (readsEveryCcd || reading.IsDue)
                reading.Value = registers.Read(address) is { } value ? DecodeCcd(value) : null;
        }

        if (readsEveryCcd)
            summary.Update();
    }

    /// <summary>The number in a name such as "CCD1 (Tdie)", or 0.</summary>
    private static int CcdNumberOf(string name) =>
        name.StartsWith("CCD", StringComparison.Ordinal) && name.EndsWith(" (Tdie)", StringComparison.Ordinal)
        && int.TryParse(name.AsSpan(3, name.Length - 3 - " (Tdie)".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : 0;
}
