using LibreHardwareMonitor.Hardware;

namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>A LibreHardwareMonitor chip that counts its updates. Only what <c>LhmSession</c> uses is implemented.</summary>
internal sealed class FakeHardware(HardwareType type, string name, params string[] identifier) : IHardware
{
    private readonly List<FakeSensor> sensors = [];
    private readonly List<IHardware> subHardware = [];

    public int Updates { get; private set; }

    public HardwareType HardwareType => type;

    public Identifier Identifier { get; } = new(identifier);

    public string Name { get; set; } = name;

    public IHardware? Parent { get; private set; }

    public ISensor[] Sensors => [.. sensors];

    public IHardware[] SubHardware => [.. subHardware];

    public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

    public event SensorEventHandler? SensorAdded { add { } remove { } }

    public event SensorEventHandler? SensorRemoved { add { } remove { } }

    public FakeHardware Add(FakeHardware child)
    {
        child.Parent = this;
        subHardware.Add(child);
        return this;
    }

    /// <summary>
    /// Adds a sensor, named <paramref name="name"/> or else "<paramref name="kind"/> #<paramref name="index"/>". A
    /// <see cref="SensorType.Control"/> sensor also gets a <see cref="FakeControl"/>.
    /// </summary>
    /// <param name="tjMax">For an Intel CPU's sensors: the temperature the reading counts down from.</param>
    public FakeSensor AddSensor(SensorType sensorType, string kind, int index, float? value, string? name = null, float? tjMax = null)
    {
        var sensor = new FakeSensor(this, sensorType, new Identifier(Identifier, kind, $"{index}"), name ?? $"{kind} #{index}", value)
        {
            Index = index,
            Parameters = tjMax is { } limit ? [new FakeParameter("TjMax [°C]", limit), new FakeParameter("TSlope [°C]", 1)] : [],
        };
        sensors.Add(sensor);
        return sensor;
    }

    public Exception? UpdateFailure { get; set; }

    public void Update()
    {
        if (UpdateFailure is not null)
            throw UpdateFailure;

        Updates++;
        foreach (var sensor in sensors)
        {
            if (!sensor.GetsNothing)
                sensor.Value = sensor.Value;
        }
    }

    /// <summary>Gets or sets what the chip tells about itself. A chip without it fails to.</summary>
    public string? Report { get; set; }

    public string GetReport() => Report ?? throw new NotSupportedException("No report.");

    public void Accept(IVisitor visitor) => throw new NotSupportedException();

    public void Traverse(IVisitor visitor) => throw new NotSupportedException();
}

internal sealed class FakeSensor : ISensor
{
    public FakeSensor(IHardware hardware, SensorType sensorType, Identifier identifier, string name, float? value)
    {
        Hardware = hardware;
        SensorType = sensorType;
        Identifier = identifier;
        Name = name;
        Value = value;
        Control = sensorType == SensorType.Control ? new FakeControl(this) : null;
    }

    /// <summary>Gets or sets what writes the control. LibreHardwareMonitor gives some devices' controls none.</summary>
    public FakeControl? Control { get; set; }

    IControl? ISensor.Control => Control;

    public IHardware Hardware { get; }

    public Identifier Identifier { get; }

    public int Index { get; init; }

    public bool IsDefaultHidden => false;

    public float? Max => null;

    public float? Min { get; private set; }

    public string Name { get; set; }

    public IReadOnlyList<IParameter> Parameters { get; init; } = [];

    public SensorType SensorType { get; }

    /// <remarks>Like LibreHardwareMonitor's own, setting it also sets a <see cref="Min"/> that was reset.</remarks>
    public float? Value
    {
        get;
        set
        {
            field = value;
            Min ??= value;
        }
    }

    /// <summary>Gets or sets whether the chip's updates leave the old value, as LibreHardwareMonitor's do without a reading.</summary>
    public bool GetsNothing { get; set; }

    public IEnumerable<SensorValue> Values => [];

    public TimeSpan ValuesTimeWindow { get; set; }

    public void ResetMin() => Min = null;

    public void ResetMax() => throw new NotSupportedException();

    public void ClearValues() => throw new NotSupportedException();

    public void Accept(IVisitor visitor) => throw new NotSupportedException();

    public void Traverse(IVisitor visitor) => throw new NotSupportedException();
}

internal sealed class FakeParameter(string name, float value) : IParameter
{
    public string Name => name;

    public float Value { get; set; } = value;

    public float DefaultValue => Value;

    public string Description => string.Empty;

    public Identifier Identifier => throw new NotSupportedException();

    public bool IsDefault { get; set; } = true;

    public ISensor Sensor => throw new NotSupportedException();

    public void Accept(IVisitor visitor) => throw new NotSupportedException();

    public void Traverse(IVisitor visitor) => throw new NotSupportedException();
}

/// <summary>A fan's PWM output that counts what was written to it.</summary>
/// <remarks>
/// Like LibreHardwareMonitor's own, it writes to the chip when its mode changes, with the value it holds, and when its
/// value changes; a value it already holds never reaches the chip.
/// </remarks>
internal sealed class FakeControl(ISensor sensor) : IControl
{
    public int Writes { get; private set; }

    /// <summary>Gets the values that reached the chip, in order.</summary>
    public List<float> ChipWrites { get; } = [];

    public ControlMode ControlMode { get; private set; } = ControlMode.Default;

    public Identifier Identifier => sensor.Identifier;

    public float MaxSoftwareValue => 100;

    public float MinSoftwareValue { get; set; }

    public ISensor Sensor => sensor;

    public float SoftwareValue { get; private set; }

    /// <summary>Makes handing the control back to the chip fail, or <see langword="null"/> to let it work.</summary>
    public Exception? ReleaseFailure { get; set; }

    /// <summary>Gets how often the chip got the control back.</summary>
    public int Releases { get; private set; }

    /// <remarks>LibreHardwareMonitor changes the mode first, and writes to the chip only when that is a change.</remarks>
    public void SetDefault()
    {
        Writes++;
        if (ControlMode == ControlMode.Default)
            return;

        ControlMode = ControlMode.Default;
        if (ReleaseFailure is not null)
            throw ReleaseFailure;

        Releases++;
    }

    public void SetSoftware(float value)
    {
        Writes++;
        if (ControlMode != ControlMode.Software)
        {
            ControlMode = ControlMode.Software;
            ChipWrites.Add(SoftwareValue);
        }

        if (SoftwareValue != value)
        {
            SoftwareValue = value;
            ChipWrites.Add(value);
        }
    }
}
