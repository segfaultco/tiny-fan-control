using System.Text;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm.Adlx;
using TinyFanControl.Hardware.Lhm.Direct;

namespace TinyFanControl.Hardware.Lhm;

/// <summary>
/// An open LibreHardwareMonitor tree, as fans, controllers and temperature sensors. A device's id is
/// <c>lhm:</c> followed by its LibreHardwareMonitor sensor identifier.
/// </summary>
internal sealed class LhmSession : IHardwareSession
{
    /// <summary>
    /// How long a GPU must be off before its sensors count as asleep. Until then they keep their last reading,
    /// so a GPU that goes off and on again doesn't take its curve's fans along.
    /// </summary>
    private static readonly TimeSpan AsleepAfter = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long the hardware must give a sensor nothing before it reads nothing. Until then it keeps its last reading,
    /// because LibreHardwareMonitor also misses one now and then, such as an AMD CPU's while another program holds its bus.
    /// A sensor that LibreHardwareMonitor itself sets to nothing reads nothing at once.
    /// </summary>
    private static readonly TimeSpan MissingAfter = TimeSpan.FromSeconds(10);

    /// <summary>The top-level hardware, including chips that nothing here can use.</summary>
    private readonly IEnumerable<IHardware> hardware;

    private readonly Action close;
    private readonly Func<HardwareType, bool> isGpuOff;
    private readonly TimeProvider time;
    private readonly RadeonFans? radeonFans;

    /// <summary>The Radeon fans driven through ADLX, with their controller's id and the chip their sensors are on.</summary>
    private readonly (string Id, RadeonFanDriver Driver, HardwareGroup Group)[] radeonDrivers;

    /// <summary>One chip that owns exposed sensors, with cached id and per-tick flags so updates allocate nothing.</summary>
    private sealed class HardwareGroup(IHardware hardware, string id, bool isGpu)
    {
        public IHardware Hardware { get; } = hardware;
        public string Id { get; } = id;
        public bool IsGpu { get; } = isGpu;

        /// <summary>The devices on the chip.</summary>
        public Source[] Sources = [];

        public bool IsDue;

        /// <summary>Whether the last update of the session updated the whole chip.</summary>
        public bool IsRead;

        public long? OffSince;

        /// <summary>Reads some of the chip's sensors without updating it all, or <see langword="null"/>.</summary>
        public IDirectReader? DirectReader;

        public DirectReading[] DirectReadings => DirectReader?.Readings ?? [];

        /// <summary>Whether a sensor in scope is one the <see cref="DirectReader"/> doesn't read.</summary>
        public bool NeedsUpdate;
    }

    /// <summary>Where a device's readings come from.</summary>
    private sealed class Source(ISensor sensor, HardwareGroup group)
    {
        public ISensor Sensor { get; } = sensor;
        public string Id { get; } = DeviceIdOf(sensor.Identifier);
        public HardwareGroup Group { get; } = group;

        /// <summary>The device's direct reading, or <see langword="null"/> when only an update of the chip reads it.</summary>
        public DirectReading? Direct { get; set; }

        /// <summary>The last reading the hardware gave, directly or by an update of the chip.</summary>
        public float? Reading = sensor.Value;

        /// <summary>Since when the hardware gives no reading, or <see langword="null"/> while it does.</summary>
        public long? MissingSince;
    }

    private readonly HardwareGroup[] groups;
    private readonly Dictionary<string, Source> sources;

    private bool disposed;

    /// <param name="hardware">The top-level hardware of an open <see cref="Computer"/>.</param>
    /// <param name="close">Closes the hardware when the session is disposed.</param>
    /// <param name="isGpuOff">Whether the GPUs of a type are powered off, asked without waking them. Never for other hardware.</param>
    /// <param name="time">The clock; tests pass their own.</param>
    /// <param name="logger">Told about the chips left out because their first update failed.</param>
    /// <param name="radeonFans">The Radeon fans AMD's ADLX tunes, or <see langword="null"/> when there are none. Disposed with the session.</param>
    /// <param name="openDirectReader">Opens what reads a chip's temperatures without updating all of it, where there is such a thing.</param>
    public LhmSession(
        IEnumerable<IHardware> hardware,
        Action close,
        Func<HardwareType, bool> isGpuOff,
        TimeProvider time,
        ILogger logger,
        RadeonFans? radeonFans = null,
        Func<IHardware, IDirectReader?>? openDirectReader = null)
    {
        this.hardware = hardware;
        this.close = close;
        this.isGpuOff = isGpuOff;
        this.time = time;
        this.radeonFans = radeonFans;

        // Most chips create their sensors, and give them their first values, on the first update. A chip that fails it
        // is left out, so that it can't fail the reads of the chips that work.
        var allHardware = Flatten(hardware).Where(item => FirstUpdate(item, logger)).ToArray();

        var sensors = allHardware
            .SelectMany(item => item.Sensors)
            .DistinctBy(sensor => sensor.Identifier.ToString())
            .ToArray();

        // By default a sensor remembers a day of its readings, which nothing here looks at: up to 260 KB each.
        foreach (var sensor in sensors)
        {
            sensor.ValuesTimeWindow = TimeSpan.Zero;
        }

        var exposedSensors = sensors
            .Where(sensor => sensor.SensorType is SensorType.Fan or SensorType.Control || IsTemperatureReading(sensor))
            .ToArray();

        var groupsByHardware = new Dictionary<IHardware, HardwareGroup>();
        var groupList = new List<HardwareGroup>();
        sources = new Dictionary<string, Source>(exposedSensors.Length, StringComparer.OrdinalIgnoreCase);

        foreach (var byHardware in exposedSensors.GroupBy(sensor => sensor.Hardware))
        {
            var chip = byHardware.Key;
            var group = new HardwareGroup(chip, chip.Identifier.ToString(), KindOf(chip) is HardwareKind.Gpu);
            group.Sources = [.. byHardware.Select(sensor => new Source(sensor, group))];
            groupsByHardware[chip] = group;
            groupList.Add(group);
            foreach (var source in group.Sources)
            {
                sources[source.Id] = source;
            }
        }

        groups = groupList.ToArray();
        if (openDirectReader is not null)
            OpenDirectReaders(openDirectReader, logger);

        var controllers = new List<DutyController>();
        var drivers = new List<(string, RadeonFanDriver, HardwareGroup)>();
        foreach (var sensor in exposedSensors.Where(sensor => sensor.SensorType == SensorType.Control))
        {
            var group = groupsByHardware[sensor.Hardware];
            if (radeonFans?.FanOf(sensor.Hardware) is not { } radeonFan)
            {
                // LibreHardwareMonitor only reads the controls of some devices, such as Aquacomputer's D5 Next: a curve
                // there would do nothing, so their fans are only read too.
                if (sensor.Control is { } control)
                    controllers.Add(CreateController(sensor, control, group));
            }
            else if (radeonFans.Drive)
            {
                var driver = radeonFans.DriverOf(radeonFan);
                var controller = CreateController(sensor, driver);
                controllers.Add(controller);
                drivers.Add((controller.Id, driver, group));
            }

            // Otherwise the fan is only read: LibreHardwareMonitor's own control writes nothing this GPU takes.
        }

        radeonDrivers = [.. drivers];
        var controllersById = controllers.ToDictionary(controller => controller.Id, StringComparer.OrdinalIgnoreCase);

        FanControllers = [.. controllers];
        Fans = exposedSensors
            .Where(sensor => sensor.SensorType == SensorType.Fan)
            .Select(sensor => CreateFan(sensor, sources[DeviceIdOf(sensor.Identifier)], controllersById))
            .ToArray();
        TemperatureSensors = exposedSensors
            .Where(IsTemperatureReading)
            .Select(sensor => CreateTemperatureSensor(sensor, sources[DeviceIdOf(sensor.Identifier)]))
            .ToArray();
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles => [];

    /// <remarks>
    /// <see cref="IHardware.Update"/> re-reads every sensor on a chip: Super I/O port reads, per-core MSR reads, a
    /// GPU driver query. Each chip with a device in scope is therefore updated once, however many of its devices
    /// are in scope. A GPU that is off is left alone: reading it would wake it, which can take over half a second. A chip
    /// whose sensors in scope can all be read directly isn't updated, unless one of them gives nothing.
    /// </remarks>
    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        // First, not last: an update that threw left its hardware here.
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            group.IsDue = false;
            group.IsRead = false;
            group.NeedsUpdate = false;
            foreach (var reading in group.DirectReadings)
                reading.IsDue = false;
        }

        if (scope.DeviceIds is HashSet<string> deviceSet)
        {
            // O(|scope|) with HashSet's value-type enumerator: zero allocations and skips scanning all sensors.
            foreach (var deviceId in deviceSet)
            {
                if (sources.TryGetValue(deviceId, out var source))
                    MarkDue(source);
            }
        }
        else
        {
            for (var i = 0; i < groups.Length; i++)
            {
                foreach (var source in groups[i].Sources)
                {
                    if (scope.Includes(source.Id))
                        MarkDue(source);
                }
            }
        }

        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            if (!group.IsDue)
                continue;

            if (group.IsGpu && IsOff(group))
                continue;

            if (group.NeedsUpdate || !TryReadDirectly(group))
                Update(group);

            TinyFanControlMetrics.RecordHardwareUpdate(group.Id);
        }

        for (var i = 0; i < radeonDrivers.Length; i++)
        {
            var (id, driver, group) = radeonDrivers[i];
            driver.Forget();
            if (group.IsRead && scope.Includes(id))
                driver.ReadBack();
        }

        return ValueTask.CompletedTask;
    }

    /// <remarks>
    /// Only what LibreHardwareMonitor says about the kinds of hardware that have fans: registers, and which Super I/O chip it
    /// found but doesn't know, which is why a board shows no fans. What it says of the motherboard starts with the serial
    /// numbers in the firmware's tables, so only the part after those is taken. A GPU that is off isn't woken.
    /// </remarks>
    public string Describe()
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        var text = new StringBuilder($"LibreHardwareMonitor {typeof(Computer).Assembly.GetName().Version}\n");
        foreach (var item in Flatten(hardware))
        {
            text.Append($"\n-- {item.HardwareType} {item.Name} ({item.Identifier})\n");
            try
            {
                text.Append(item.HardwareType switch
                {
                    HardwareType.Motherboard => LpcReportOf(item.GetReport()),
                    HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Cpu => item.GetReport(),
                    HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => isGpuOff(item.HardwareType) ? "Off, and left so." : item.GetReport(),
                    _ => null,
                });
            }
            catch (Exception exception)
            {
                text.Append(exception);
            }
        }

        if (radeonFans is not null)
            text.Append(radeonFans.Describe());

        foreach (var group in groups.Where(group => group.DirectReader is not null))
            text.Append($"\n-- Read directly from {group.Id}: {string.Join(", ", group.DirectReadings.Select(reading => reading.Sensor.Name))}\n");

        return text.ToString();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreach (var group in groups)
            group.DirectReader?.Dispose();

        // ADLX first: it reaches the GPU through the same ADL that closing LibreHardwareMonitor ends.
        try
        {
            radeonFans?.Dispose();
        }
        finally
        {
            close();
        }
    }

    /// <summary>
    /// Opens the direct readers there are, and keeps those that read what LibreHardwareMonitor does. Not for several chips
    /// of a kind: nothing tells a reader which of them it should read.
    /// </summary>
    private void OpenDirectReaders(Func<IHardware, IDirectReader?> open, ILogger logger)
    {
        var chips = Flatten(hardware).ToArray();
        foreach (var group in groups)
        {
            if (chips.Count(chip => chip.HardwareType == group.Hardware.HardwareType) > 1 || open(group.Hardware) is not { } reader)
                continue;

            if (!DirectReaders.Agrees(reader, group.Hardware, logger))
            {
                reader.Dispose();
                continue;
            }

            group.DirectReader = reader;
            foreach (var reading in reader.Readings)
                sources[DeviceIdOf(reading.Sensor.Identifier)].Direct = reading;
        }
    }

    private static void MarkDue(Source source)
    {
        source.Group.IsDue = true;
        if (source.Direct is { } reading)
            reading.IsDue = true;
        else
            source.Group.NeedsUpdate = true;
    }

    /// <summary>Reads the group's sensors in scope directly, or gets <see langword="false"/> when one of them gave nothing.</summary>
    private static bool TryReadDirectly(HardwareGroup group)
    {
        if (group.DirectReader is not { } reader)
            return false;

        reader.Read();
        var gaveAll = true;
        foreach (var source in group.Sources)
        {
            if (source.Direct is not { IsDue: true } direct)
                continue;

            if (direct.Value is { } value)
                (source.Reading, source.MissingSince) = (value, null);
            else
                gaveAll = false;
        }

        return gaveAll;
    }

    /// <summary>Updates the whole chip, and finds which of its sensors got a reading.</summary>
    /// <remarks>
    /// LibreHardwareMonitor leaves most sensors their old value without one, such as a board's once its probe is unplugged, and
    /// doesn't say so. But setting a value also sets the lowest one seen, which nothing here uses: cleared before the update, it
    /// is still missing after it unless the sensor was given a value, even the same.
    /// </remarks>
    private void Update(HardwareGroup group)
    {
        foreach (var source in group.Sources)
            source.Sensor.ResetMin();

        group.Hardware.Update();
        group.IsRead = true;

        foreach (var source in group.Sources)
        {
            var value = source.Sensor.Value;
            if (value is null || source.Sensor.Min is not null)
                (source.Reading, source.MissingSince) = (value, null);
            else
                source.MissingSince ??= time.GetTimestamp();
        }
    }

    private bool IsOff(HardwareGroup group)
    {
        if (!isGpuOff(group.Hardware.HardwareType))
        {
            group.OffSince = null;
            return false;
        }

        if (group.OffSince is null)
        {
            // A missed sample on the way to sleep is normal, but an expired reading must stay missing.
            group.OffSince = time.GetTimestamp();
            foreach (var source in group.Sources)
                (source.Reading, source.MissingSince) = (ReadingOf(source), null);
        }

        return true;
    }

    private bool IsAsleep(HardwareGroup group) =>
        group.OffSince is { } since && time.GetElapsedTime(since) >= AsleepAfter;

    /// <summary>Gets the newest reading, or <see langword="null"/> when the hardware sleeps or gives none any more.</summary>
    private float? ReadingOf(Source source) =>
        IsAsleep(source.Group) || (source.MissingSince is { } since && time.GetElapsedTime(since) >= MissingAfter) ? null
        : source.Reading;

    private static IEnumerable<IHardware> Flatten(IEnumerable<IHardware> hardware) =>
        hardware.SelectMany(item => Flatten(item.SubHardware).Prepend(item));

    /// <summary>Gives <paramref name="hardware"/> its first update, and tells whether that worked.</summary>
    private static bool FirstUpdate(IHardware hardware, ILogger logger)
    {
        try
        {
            hardware.Update();
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "LibreHardwareMonitor could not read {Hardware}; its fans and sensors are left out.", hardware.Name);
            return false;
        }
    }

    /// <summary>
    /// Whether a temperature sensor is a reading a curve should follow. "Distance to TjMax" is derived from the core
    /// temperature, and listing it would double the per-core sensors listed and serialized, so it is left out.
    /// </summary>
    private static bool IsTemperatureReading(ISensor sensor) =>
        sensor.SensorType == SensorType.Temperature &&
        !sensor.Name.EndsWith("Distance to TjMax", StringComparison.OrdinalIgnoreCase);

    private FanDevice CreateFan(ISensor sensor, Source source, IReadOnlyDictionary<string, DutyController> controllersById)
    {
        var controller = ControlOf(sensor) is { } control ? controllersById.GetValueOrDefault(DeviceIdOf(control.Identifier)) : null;

        return new FanDevice(DeviceIdOf(sensor.Identifier))
        {
            Name = NameOf(sensor),
            HardwareName = sensor.Hardware.Name,
            HardwareKind = KindOf(sensor.Hardware),
            FanController = controller,
            RefreshHandler = _ => ValueTask.FromResult(ReadingOf(source)),
        };
    }

    /// <summary>Finds the control that drives <paramref name="fan"/>, or <see langword="null"/> when none does.</summary>
    /// <remarks>
    /// The number decides: /fan/N is driven by /control/N. Some motherboards cross them, though: on an ASUS P8P67, the
    /// output with the first chassis fan's number drives the second. So when all of a motherboard chip's controls are
    /// named after its fans, rather than "Fan Control #1", the name decides. A GPU's names only count its fans up, where
    /// its numbers come from the driver.
    /// </remarks>
    private static ISensor? ControlOf(ISensor fan)
    {
        var fans = fan.Hardware.Sensors.Where(sensor => sensor.SensorType == SensorType.Fan).ToArray();
        var controls = fan.Hardware.Sensors.Where(sensor => sensor.SensorType == SensorType.Control).ToArray();
        var byName = fan.Hardware.HardwareType == HardwareType.SuperIO &&
            controls.All(control => fans.Any(candidate => candidate.Name == control.Name));

        return controls.FirstOrDefault(control => byName ? control.Name == fan.Name : control.Index == fan.Index);
    }

    /// <remarks>
    /// <para>
    /// Dispose closes the chip behind each control, so the handlers refuse once the session is disposed rather than
    /// write to a closed chip.
    /// </para>
    /// <para>
    /// The control sensor's value is the duty the chip runs, read from its output register by the chip's update, so it
    /// is the read-back. Only the control's minimum is taken: a GPU driver holds a floor, and a maximum below 100 %
    /// that a driver misreports would cap the fan, where a minimum too high only makes it louder.
    /// </para>
    /// </remarks>
    private DutyController CreateController(ISensor sensor, IControl control, HardwareGroup group)
    {
        var releaseFailed = false;
        return new(DeviceIdOf(sensor.Identifier), MinimumOf(control))
        {
            SetDutyHandler = (speed, _) =>
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                // No Update() first: writing the duty cycle needs no fresh readings.
                Write(control, speed);
                return Task.CompletedTask;
            },
            ReleaseHandler = _ =>
            {
                ObjectDisposedException.ThrowIf(disposed, this);

                // LibreHardwareMonitor takes a control for handed back before it writes that to the chip, and then does nothing
                // when asked again. So a control it failed for is first set to the speed it has.
                if (releaseFailed)
                    control.SetSoftware(control.SoftwareValue);

                releaseFailed = true;
                Release(control);
                releaseFailed = false;
                return Task.CompletedTask;
            },
            ReadBackHandler = _ => ValueTask.FromResult(group.IsRead ? sensor.Value : null),
        };
    }

    /// <summary>A Radeon fan's controller, which drives the fan through ADLX rather than the control's own writes.</summary>
    /// <remarks>Its read-back is the speed of the curve the driver holds, read only while the fan is driven.</remarks>
    private DutyController CreateController(ISensor sensor, RadeonFanDriver driver)
    {
        var range = driver.SpeedRange;
        var minimum = Math.Clamp(range.Min, 0, 100);
        return new(DeviceIdOf(sensor.Identifier), minimum, Math.Clamp(range.Max, minimum, 100), Math.Max(range.Step, 1))
        {
            SetDutyHandler = (speed, _) =>
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                driver.SetDuty(speed);
                return Task.CompletedTask;
            },
            ReleaseHandler = _ =>
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                driver.Release();
                return Task.CompletedTask;
            },
            ReadBackHandler = _ => ValueTask.FromResult(driver.ReadSpeed),
        };
    }

    /// <summary>Gets the lowest duty <paramref name="control"/> takes, or 0 when it doesn't say anything sensible.</summary>
    private static float MinimumOf(IControl control) =>
        control is { MinSoftwareValue: >= 0f and < 100f and var minimum } ? minimum : 0f;

    /// <summary>Writes <paramref name="speed"/> to <paramref name="control"/>, also when it already holds it.</summary>
    /// <remarks>
    /// LibreHardwareMonitor writes a control's value only when it changes, so writing the value it holds again would
    /// never reach a chip that lost it. The next float up truncates to the same register value, or the next one: at
    /// most 1/255 more.
    /// </remarks>
    private static void Write(IControl control, float speed)
    {
        control.SetSoftware(control.ControlMode == ControlMode.Software && control.SoftwareValue == speed
            ? MathF.BitIncrement(speed)
            : speed);
    }

    private TemperatureSensor CreateTemperatureSensor(ISensor sensor, Source source) => new(DeviceIdOf(sensor.Identifier))
    {
        Name = NameOf(sensor),
        HardwareName = sensor.Hardware.Name,
        HardwareKind = KindOf(sensor.Hardware),
        RefreshHandler = _ => ValueTask.FromResult(ReadingOf(source)),
        IsAsleepHandler = () => IsAsleep(source.Group),
    };

    /// <summary>Hands <paramref name="control"/> back to the chip, unless the chip already has it.</summary>
    /// <remarks>
    /// LibreHardwareMonitor hands a control back by restoring what it found when it opened the chip. After a crash that
    /// is the speed the crashed run left behind, which this can't undo. Never writing to a control nobody drove also
    /// keeps a second session off the service's fans.
    /// </remarks>
    private static void Release(IControl control)
    {
        if (control.ControlMode == ControlMode.Software)
        {
            control.SetDefault();
        }
    }

    /// <summary>The part of a motherboard's report about its Super I/O chips, or empty when it has none.</summary>
    private static string LpcReportOf(string? report) =>
        report?.IndexOf("\nLpcIO", StringComparison.Ordinal) is { } start and >= 0 ? report[(start + 1)..] : string.Empty;

    private static string DeviceIdOf(Identifier identifier) => $"{LhmBackend.BackendId}:{identifier}";

    private static string NameOf(ISensor sensor) => $"{sensor.Hardware.Name} - {sensor.Name}";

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
