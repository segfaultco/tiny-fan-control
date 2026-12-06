using FanControl.Core.Diagnostics;
using FanControl.Core.Hardware;
using FanControl.Core.Models;
using LibreHardwareMonitor.Hardware;

namespace FanControl.Hardware.Lhm;

/// <summary>
/// An open LibreHardwareMonitor tree, as fans, controllers and temperature sensors. A device's id is
/// <c>lhm:</c> followed by its LibreHardwareMonitor sensor identifier.
/// </summary>
internal sealed class LhmSession : IHardwareSession
{
    private readonly Action close;

    /// <summary>The chip behind each fan and temperature sensor, which is what an update reads.</summary>
    private readonly (string DeviceId, IHardware Hardware)[] owners;

    /// <summary>The chips the current update reads. Kept between updates so a tick allocates nothing.</summary>
    private readonly HashSet<IHardware> dueHardware = [];

    private bool disposed;

    /// <param name="hardware">The top-level hardware of an open <see cref="Computer"/>.</param>
    /// <param name="close">Closes the hardware when the session is disposed.</param>
    public LhmSession(IEnumerable<IHardware> hardware, Action close)
    {
        this.close = close;

        var allHardware = Flatten(hardware).ToArray();

        // Most chips create their sensors, and give them their first values, on the first update.
        foreach (var item in allHardware)
        {
            item.Update();
        }

        var sensors = allHardware
            .SelectMany(item => item.Sensors)
            .DistinctBy(sensor => sensor.Identifier.ToString())
            .ToArray();

        var controllers = sensors.Where(sensor => sensor.SensorType == SensorType.Control).Select(CreateController).ToArray();
        var controllersById = controllers.ToDictionary(controller => controller.Id, StringComparer.OrdinalIgnoreCase);

        FanControllers = controllers;
        Fans = sensors.Where(sensor => sensor.SensorType == SensorType.Fan).Select(sensor => CreateFan(sensor, controllersById)).ToArray();
        TemperatureSensors = sensors.Where(IsTemperatureReading).Select(CreateTemperatureSensor).ToArray();

        owners = sensors
            .Where(sensor => sensor.SensorType == SensorType.Fan || IsTemperatureReading(sensor))
            .Select(sensor => (DeviceIdOf(sensor.Identifier), sensor.Hardware))
            .ToArray();
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles => [];

    /// <remarks>
    /// <see cref="IHardware.Update"/> re-reads every sensor on a chip: Super I/O port reads, per-core MSR reads, a
    /// GPU driver query. Each chip with a device in scope is therefore updated once, however many of its devices
    /// are in scope.
    /// </remarks>
    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var (deviceId, hardware) in owners)
        {
            if (scope.Includes(deviceId))
            {
                dueHardware.Add(hardware);
            }
        }

        foreach (var hardware in dueHardware)
        {
            hardware.Update();
            FanControlMetrics.RecordHardwareUpdate(hardware.Identifier.ToString());
        }

        dueHardware.Clear();
        return ValueTask.CompletedTask;
    }

    /// <remarks>
    /// LibreHardwareMonitor hands a control back by restoring what it found when it opened the chip. After a crash
    /// that is the speed the crashed run left behind, so this can't undo it; only controls this session drove are
    /// released.
    /// </remarks>
    public async ValueTask ReleaseAllAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var controller in FanControllers)
        {
            await controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        close();
    }

    private static IEnumerable<IHardware> Flatten(IEnumerable<IHardware> hardware) =>
        hardware.SelectMany(item => Flatten(item.SubHardware).Prepend(item));

    /// <summary>
    /// Whether a temperature sensor is a reading a curve should follow. "Distance to TjMax" is derived from the core
    /// temperature, and listing it would double the per-core sensors listed and serialized, so it is left out.
    /// </summary>
    private static bool IsTemperatureReading(ISensor sensor) =>
        sensor.SensorType == SensorType.Temperature &&
        !sensor.Name.EndsWith("Distance to TjMax", StringComparison.OrdinalIgnoreCase);

    private static FanDevice CreateFan(ISensor sensor, IReadOnlyDictionary<string, DutyController> controllersById)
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
            RefreshHandler = _ => ValueTask.FromResult(sensor.Value),
        };
    }

    /// <remarks>
    /// Dispose closes the chip behind each control, so the handlers refuse once the session is disposed rather than
    /// write to a closed chip.
    /// </remarks>
    private DutyController CreateController(ISensor sensor) => new(DeviceIdOf(sensor.Identifier))
    {
        Name = NameOf(sensor),
        SetDutyHandler = (speed, _) =>
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // No Update() first: writing the duty cycle needs no fresh readings.
            sensor.Control?.SetSoftware(speed);
            return Task.CompletedTask;
        },
        ReleaseHandler = _ =>
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Release(sensor.Control);
            return Task.CompletedTask;
        },
    };

    private static TemperatureSensor CreateTemperatureSensor(ISensor sensor) => new(DeviceIdOf(sensor.Identifier))
    {
        Name = NameOf(sensor),
        HardwareName = sensor.Hardware.Name,
        HardwareKind = KindOf(sensor.Hardware),
        RefreshHandler = _ => ValueTask.FromResult(sensor.Value),
    };

    /// <summary>Hands <paramref name="control"/> back to the chip, unless the chip already has it.</summary>
    /// <remarks>Never writing to a control nobody drove keeps a second session (the CLI next to the service) off the service's fans.</remarks>
    private static void Release(IControl? control)
    {
        if (control?.ControlMode == ControlMode.Software)
        {
            control.SetDefault();
        }
    }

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
