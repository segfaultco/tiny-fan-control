using System.Text;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Lhm.Adlx;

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

    /// <summary>The top-level hardware, including chips that nothing here can use.</summary>
    private readonly IEnumerable<IHardware> hardware;

    private readonly Action close;
    private readonly Func<HardwareType, bool> isGpuOff;
    private readonly TimeProvider time;
    private readonly RadeonFans? radeonFans;

    /// <summary>The Radeon fans driven through ADLX, with their controller's id and the chip their sensors are on.</summary>
    private readonly (string Id, RadeonFanDriver Driver, HardwareGroup Group)[] radeonDrivers;

    /// <summary>One chip that owns exposed sensors, with cached id and per-tick flags so updates allocate nothing.</summary>
    private sealed class HardwareGroup(IHardware hardware, string id, bool isGpu, string[] deviceIds)
    {
        public IHardware Hardware { get; } = hardware;
        public string Id { get; } = id;
        public bool IsGpu { get; } = isGpu;
        public string[] DeviceIds { get; } = deviceIds;
        public bool IsDue;
        public bool IsRead;
        public long? OffSince;
    }

    private readonly HardwareGroup[] groups;
    private readonly Dictionary<string, HardwareGroup> groupByDeviceId;

    private bool disposed;

    /// <param name="hardware">The top-level hardware of an open <see cref="Computer"/>.</param>
    /// <param name="close">Closes the hardware when the session is disposed.</param>
    /// <param name="isGpuOff">Whether the GPUs of a type are powered off, asked without waking them. Never for other hardware.</param>
    /// <param name="time">The clock; tests pass their own.</param>
    /// <param name="logger">Told about the chips left out because their first update failed.</param>
    /// <param name="radeonFans">The Radeon fans AMD's ADLX tunes, or <see langword="null"/> when there are none. Disposed with the session.</param>
    public LhmSession(IEnumerable<IHardware> hardware, Action close, Func<HardwareType, bool> isGpuOff, TimeProvider time, ILogger logger, RadeonFans? radeonFans = null)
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
        groupByDeviceId = new Dictionary<string, HardwareGroup>(exposedSensors.Length, StringComparer.OrdinalIgnoreCase);

        foreach (var byHardware in exposedSensors.GroupBy(sensor => sensor.Hardware))
        {
            var chip = byHardware.Key;
            var ids = byHardware.Select(sensor => DeviceIdOf(sensor.Identifier)).ToArray();
            var group = new HardwareGroup(chip, chip.Identifier.ToString(), IsGpuHardware(chip.HardwareType), ids);
            groupsByHardware[chip] = group;
            groupList.Add(group);
            foreach (var id in ids)
            {
                groupByDeviceId[id] = group;
            }
        }

        groups = groupList.ToArray();

        var controllers = new List<DutyController>();
        var drivers = new List<(string, RadeonFanDriver, HardwareGroup)>();
        foreach (var sensor in exposedSensors.Where(sensor => sensor.SensorType == SensorType.Control))
        {
            var group = groupsByHardware[sensor.Hardware];
            if (radeonFans?.FanOf(sensor.Hardware) is not { } radeonFan)
            {
                controllers.Add(CreateController(sensor, group));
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
            .Select(sensor => CreateFan(sensor, groupsByHardware[sensor.Hardware], controllersById))
            .ToArray();
        TemperatureSensors = exposedSensors
            .Where(IsTemperatureReading)
            .Select(sensor => CreateTemperatureSensor(sensor, groupsByHardware[sensor.Hardware]))
            .ToArray();
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles => [];

    /// <remarks>
    /// <see cref="IHardware.Update"/> re-reads every sensor on a chip: Super I/O port reads, per-core MSR reads, a
    /// GPU driver query. Each chip with a device in scope is therefore updated once, however many of its devices
    /// are in scope. A GPU that is off is left alone: reading it would wake it, which can take over half a second.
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
        }

        if (scope.IsAll)
        {
            for (var i = 0; i < groups.Length; i++)
            {
                groups[i].IsDue = true;
            }
        }
        else if (scope.DeviceIds is HashSet<string> deviceSet)
        {
            // O(|scope|) with HashSet's value-type enumerator: zero allocations and skips scanning all sensors.
            foreach (var deviceId in deviceSet)
            {
                if (groupByDeviceId.TryGetValue(deviceId, out var group))
                {
                    group.IsDue = true;
                }
            }
        }
        else
        {
            for (var i = 0; i < groups.Length; i++)
            {
                var group = groups[i];
                var ids = group.DeviceIds;
                for (var j = 0; j < ids.Length; j++)
                {
                    if (scope.Includes(ids[j]))
                    {
                        group.IsDue = true;
                        break;
                    }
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

            group.Hardware.Update();
            group.IsRead = true;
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

        return text.ToString();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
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

    private bool IsOff(HardwareGroup group)
    {
        if (!isGpuOff(group.Hardware.HardwareType))
        {
            group.OffSince = null;
            return false;
        }

        group.OffSince ??= time.GetTimestamp();
        return true;
    }

    private bool IsAsleep(HardwareGroup group) =>
        group.OffSince is { } since && time.GetElapsedTime(since) >= AsleepAfter;

    private static bool IsGpuHardware(HardwareType type) =>
        type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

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

    private FanDevice CreateFan(ISensor sensor, HardwareGroup group, IReadOnlyDictionary<string, DutyController> controllersById)
    {
        // A fan header's tachometer and its PWM output share a number: /fan/N is driven by /control/N.
        var controlIdentifier = sensor.Identifier.ToString().Replace("/fan/", "/control/", StringComparison.OrdinalIgnoreCase);
        controllersById.TryGetValue(DeviceIdOf(controlIdentifier), out var controller);

        return new FanDevice(DeviceIdOf(sensor.Identifier))
        {
            Name = NameOf(sensor),
            HardwareName = sensor.Hardware.Name,
            HardwareKind = KindOf(sensor.Hardware),
            FanController = controller,
            RefreshHandler = _ => ValueTask.FromResult(IsAsleep(group) ? null : sensor.Value),
        };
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
    private DutyController CreateController(ISensor sensor, HardwareGroup group) => new(DeviceIdOf(sensor.Identifier), MinimumOf(sensor.Control))
    {
        SetDutyHandler = (speed, _) =>
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // No Update() first: writing the duty cycle needs no fresh readings.
            Write(sensor.Control, speed);
            return Task.CompletedTask;
        },
        ReleaseHandler = _ =>
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Release(sensor.Control);
            return Task.CompletedTask;
        },
        ReadBackHandler = _ => ValueTask.FromResult(group.IsRead ? sensor.Value : null),
    };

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
    private static float MinimumOf(IControl? control) =>
        control is { MinSoftwareValue: >= 0f and < 100f and var minimum } ? minimum : 0f;

    /// <summary>Writes <paramref name="speed"/> to <paramref name="control"/>, also when it already holds it.</summary>
    /// <remarks>
    /// LibreHardwareMonitor writes a control's value only when it changes, so writing the value it holds again would
    /// never reach a chip that lost it. The next float up truncates to the same register value, or the next one: at
    /// most 1/255 more.
    /// </remarks>
    private static void Write(IControl? control, float speed)
    {
        if (control is null)
            return;

        control.SetSoftware(control.ControlMode == ControlMode.Software && control.SoftwareValue == speed
            ? MathF.BitIncrement(speed)
            : speed);
    }

    private TemperatureSensor CreateTemperatureSensor(ISensor sensor, HardwareGroup group) => new(DeviceIdOf(sensor.Identifier))
    {
        Name = NameOf(sensor),
        HardwareName = sensor.Hardware.Name,
        HardwareKind = KindOf(sensor.Hardware),
        RefreshHandler = _ => ValueTask.FromResult(IsAsleep(group) ? null : sensor.Value),
        IsAsleepHandler = () => IsAsleep(group),
    };

    /// <summary>Hands <paramref name="control"/> back to the chip, unless the chip already has it.</summary>
    /// <remarks>
    /// LibreHardwareMonitor hands a control back by restoring what it found when it opened the chip. After a crash that
    /// is the speed the crashed run left behind, which this can't undo. Never writing to a control nobody drove also
    /// keeps a second session off the service's fans.
    /// </remarks>
    private static void Release(IControl? control)
    {
        if (control?.ControlMode == ControlMode.Software)
        {
            control.SetDefault();
        }
    }

    /// <summary>The part of a motherboard's report about its Super I/O chips, or empty when it has none.</summary>
    private static string LpcReportOf(string? report) =>
        report?.IndexOf("\nLpcIO", StringComparison.Ordinal) is { } start and >= 0 ? report[(start + 1)..] : string.Empty;

    private static string DeviceIdOf(Identifier identifier) => DeviceIdOf(identifier.ToString());

    private static string DeviceIdOf(string identifier) => $"{LhmBackend.BackendId}:{identifier}";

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
