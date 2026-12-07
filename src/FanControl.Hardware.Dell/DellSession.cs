using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.Hardware.Platform;

namespace FanControl.Hardware.Dell;

/// <summary>A Dell laptop's fans, temperatures and thermal modes.</summary>
/// <remarks>
/// The firmware gives up all its fans or none. So while one is driven, a fan that isn't runs at its highest level: the
/// firmware isn't cooling with it, and nobody else says how fast it must be.
/// </remarks>
internal sealed class DellSession : IHardwareSession
{
    private const uint SetLevelCommand = 0x01A3;
    private const uint SpeedCommand = 0x02A3;
    private const uint TemperatureCommand = 0x10A3;
    private const uint TakeFansCommand = 0x34A3;
    private const uint ReturnFansCommand = 0x35A3;

    private const uint ReadMode = 0;
    private const uint SelectMode = 1;

    /// <summary>Sensors read as more than this, or 0, when they have no temperature.</summary>
    private const uint MaxTemperature = 127;

    private const string ProfilesId = $"{DellBackend.BackendId}:profiles";

    /// <summary>The percentages are the speeds the firmware states for an XPS 15 9500, of 2800 and 4800 RPM.</summary>
    private static readonly FanLevel[] Levels = [new("Off", 0), new("Low", 58), new("High", 100)];

    private static readonly (uint Mode, ThermalProfile Profile)[] Modes =
    [
        (4, new($"{DellBackend.BackendId}:profile/quiet", "Quiet")),
        (2, new($"{DellBackend.BackendId}:profile/cool", "Cool")),
        (1, new($"{DellBackend.BackendId}:profile/balanced", "Balanced")),
        (8, new($"{DellBackend.BackendId}:profile/performance", "Performance")),
    ];

    private readonly IDellFirmware firmware;
    private readonly DrivenMark drivenMark;

    // What the last update read, by the fan's or sensor's index.
    private readonly float?[] fanSpeeds;
    private readonly float?[] temperatures;
    private uint? mode;

    private bool disposed;

    public DellSession(IDellFirmware firmware, string model, DrivenMark drivenMark)
    {
        this.firmware = firmware;
        this.drivenMark = drivenMark;

        var fans = DellDevices.ReadFanNames(firmware);
        fanSpeeds = new float?[fans.Length];

        var sensors = DellDevices.ReadSensors(firmware);
        temperatures = new float?[sensors.Length];

        Fans = fans.Select((name, index) => CreateFan(model, name, index)).ToArray();
        FanControllers = Fans.Select(fan => fan.FanController).OfType<FanController>().ToArray();
        TemperatureSensors = sensors.Select((sensor, index) => CreateSensor(model, sensor.Name, sensor.Kind, index)).ToArray();
        ThermalProfiles = firmware.RunThermal(ReadMode, 0) is { Supported: > 0 and var supported } ? [CreateProfiles(model, supported)] : [];
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; }

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        for (var index = 0; index < Fans.Count; index++)
        {
            if (scope.Includes(Fans[index].Id))
                fanSpeeds[index] = firmware.Run(SpeedCommand, (uint)index);
        }

        for (var index = 0; index < TemperatureSensors.Count; index++)
        {
            if (scope.Includes(TemperatureSensors[index].Id))
                temperatures[index] = firmware.Run(TemperatureCommand, (uint)index) is > 0 and <= MaxTemperature and var temperature ? temperature : null;
        }

        if (ThermalProfiles.Count > 0 && scope.Includes(ProfilesId))
            mode = firmware.RunThermal(ReadMode, 0)?.Current;

        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        firmware.Dispose();
    }

    private FanDevice CreateFan(string model, string name, int index)
    {
        var id = $"{DellBackend.BackendId}:fan/{index}";
        return new FanDevice(id)
        {
            Name = $"{model} - {name}",
            HardwareName = model,
            HardwareKind = HardwareKind.Motherboard,
            FanController = new LevelController(id, Levels)
            {
                Name = $"{model} - {name}",
                AcquireHandler = _ => Acquire(),
                SetLevelHandler = (level, _) => SetLevel(index, level),
                ReleaseHandler = _ => Release(index),
            },
            RefreshHandler = _ => ValueTask.FromResult(fanSpeeds[index]),
        };
    }

    private TemperatureSensor CreateSensor(string model, string name, HardwareKind kind, int index) =>
        new($"{DellBackend.BackendId}:temperature/{index}")
        {
            Name = $"{model} - {name}",
            HardwareName = model,
            HardwareKind = kind,
            RefreshHandler = _ => ValueTask.FromResult(temperatures[index]),
        };

    private ThermalProfileControl CreateProfiles(string model, uint supported) =>
        new(ProfilesId, Modes.Where(entry => (entry.Mode & supported) != 0).Select(entry => entry.Profile))
        {
            Name = model,
            RefreshHandler = _ => ValueTask.FromResult(ProfileIdOf(mode)),
            SelectHandler = (profileId, _) => SelectProfile(profileId),
        };

    private Task Acquire()
    {
        ThrowIfDisposed();
        if (!IsAnyFanDriven)
        {
            drivenMark.Set();
            Write(TakeFansCommand, 0);
            for (var fan = 0; fan < Fans.Count; fan++)
                WriteLevel(fan, Levels.Length - 1);
        }

        return Task.CompletedTask;
    }

    private Task SetLevel(int fan, int level)
    {
        ThrowIfDisposed();
        WriteLevel(fan, level);
        return Task.CompletedTask;
    }

    private Task Release(int fan)
    {
        ThrowIfDisposed();
        if (IsAnyFanDriven)
        {
            WriteLevel(fan, Levels.Length - 1);
        }
        else if (drivenMark.IsSet)
        {
            Write(ReturnFansCommand, 0);
            drivenMark.Clear();
        }

        return Task.CompletedTask;
    }

    private Task SelectProfile(string profileId)
    {
        ThrowIfDisposed();
        var newMode = Modes.Single(entry => entry.Profile.Id == profileId).Mode;
        if (firmware.RunThermal(ReadMode, 0) is not { } current || firmware.RunThermal(SelectMode, (current.AcousticMode << 8) | newMode) is null)
            throw new InvalidOperationException("The firmware refused the thermal profile.");

        return Task.CompletedTask;
    }

    private void WriteLevel(int fan, int level) => Write(SetLevelCommand, (uint)(fan | (level << 8)));

    private void Write(uint command, uint argument)
    {
        if (firmware.Run(command, argument) is null)
            throw new InvalidOperationException($"The firmware refused fan command 0x{command:X4}.");
    }

    /// <summary>Not counting a fan that is just being taken or handed back.</summary>
    private bool IsAnyFanDriven => FanControllers.Any(controller => controller.IsAcquired);

    private static string? ProfileIdOf(uint? mode) => Modes.FirstOrDefault(entry => entry.Mode == mode).Profile?.Id;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
