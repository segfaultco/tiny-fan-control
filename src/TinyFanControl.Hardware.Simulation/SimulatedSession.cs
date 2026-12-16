using TinyFanControl.Core.Diagnostics;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.Hardware.Simulation;

internal sealed class SimulatedSession : IHardwareSession
{
    private static readonly FanLevel[] Levels = [new("Off", 0f), new("Low", 35f), new("Medium", 65f), new("High", 100f)];

    private static readonly FirmwareCurveShape Shape = new([30, 40, 50, 60, 70, 80, 90], minPercent: 20, maxPercent: 100);

    private static readonly string ProfilesId = DeviceIdOf("profiles");

    private readonly SimulatedBackend backend;

    /// <summary>What the last update read, by index into the backend's sensors and fans.</summary>
    private readonly float?[] temperatures;
    private readonly float?[] rpms;

    /// <summary>The duty each fan ran at the last update, or <see langword="null"/> when that update didn't read it.</summary>
    private readonly float?[] duties;

    /// <summary>The name of the thermal profile the last update read, and its cached device id.</summary>
    private readonly Dictionary<string, string> profileIdsByName = new(StringComparer.Ordinal);
    private string? activeProfile;
    private string? activeProfileId;

    private bool disposed;

    public SimulatedSession(SimulatedBackend backend)
    {
        this.backend = backend;
        temperatures = new float?[backend.Sensors.Count];
        rpms = new float?[backend.Fans.Count];
        duties = new float?[backend.Fans.Count];

        TemperatureSensors = backend.Sensors.Select((sensor, index) => new TemperatureSensor(DeviceIdOf(sensor.LocalId))
        {
            Name = sensor.LocalId,
            HardwareName = "Simulation",
            RefreshHandler = _ => ValueTask.FromResult(temperatures[index]),
            IsAsleepHandler = () => sensor.IsAsleep,
        }).ToArray();

        Fans = backend.Fans.Select((fan, index) => new FanDevice(DeviceIdOf(fan.LocalId))
        {
            Name = fan.LocalId,
            HardwareName = "Simulation",
            FanController = CreateController(fan, index),
            RefreshHandler = _ => ValueTask.FromResult(rpms[index]),
        }).ToArray();

        FanControllers = Fans.Select(fan => fan.FanController).OfType<FanController>().ToArray();

        foreach (var name in backend.ThermalProfiles)
        {
            profileIdsByName[name] = ProfileIdOf(name);
        }

        ThermalProfiles = backend.ThermalProfiles.Count > 0 ? [CreateProfileControl()] : [];
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; }

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var read = false;
        for (var index = 0; index < temperatures.Length; index++)
        {
            if (scope.Includes(TemperatureSensors[index].Id))
            {
                temperatures[index] = backend.Sensors[index].Temperature;
                read = true;
            }
        }

        for (var index = 0; index < rpms.Length; index++)
        {
            // A fan's controller has the fan's id, so a scope asking for either reads both.
            if (scope.Includes(Fans[index].Id))
            {
                rpms[index] = backend.Fans[index].Rpm;
                duties[index] = backend.Fans[index].Percent;
                read = true;
            }
            else
            {
                duties[index] = null;
            }
        }

        if (scope.Includes(ProfilesId))
        {
            var current = backend.ActiveThermalProfile;
            if (!string.Equals(current, activeProfile, StringComparison.Ordinal))
            {
                activeProfile = current;
                activeProfileId = current is null
                    ? null
                    : profileIdsByName.TryGetValue(current, out var id) ? id : ProfileIdOf(current);
            }

            read = true;
        }

        if (read)
        {
            backend.Reads++;
            TinyFanControlMetrics.RecordHardwareUpdate(backend.Id);
        }

        return ValueTask.CompletedTask;
    }

    public void Dispose() => disposed = true;

    private FanController? CreateController(SimulatedFan fan, int index) => fan.Control switch
    {
        SimulatedControl.Duty => CreateDutyController(fan, index),
        SimulatedControl.Levels => CreateLevelController(fan),
        SimulatedControl.FirmwareCurve => CreateFirmwareCurveController(fan),
        SimulatedControl.Boost => CreateBoostController(fan),
        SimulatedControl.None => null,
        _ => throw new ArgumentOutOfRangeException(nameof(fan), fan.Control, "Unknown simulated control."),
    };

    private DutyController CreateDutyController(SimulatedFan fan, int index) => new(DeviceIdOf(fan.LocalId))
    {
        AcquireHandler = Acquire(fan),
        ReleaseHandler = Release(fan),
        SetDutyHandler = WriteHandler<float>(fan, percent =>
        {
            if (fan.LostWrites > 0)
                fan.LostWrites--;
            else
                fan.Percent = percent;
        }),
        ReadBackHandler = _ => ValueTask.FromResult(duties[index]),
    };

    private LevelController CreateLevelController(SimulatedFan fan) => new(DeviceIdOf(fan.LocalId), Levels)
    {
        AcquireHandler = Acquire(fan),
        ReleaseHandler = Release(fan),
        SetLevelHandler = WriteHandler<int>(fan, level => fan.Level = level),
    };

    private FirmwareCurveController CreateFirmwareCurveController(SimulatedFan fan) => new(DeviceIdOf(fan.LocalId), Shape)
    {
        AcquireHandler = Acquire(fan),
        ReleaseHandler = Release(fan),
        UploadHandler = WriteHandler<FirmwareCurveTable>(fan, table => fan.Table = table),
        ReadBackHandler = _ => ReadTable(fan),
    };

    private BoostController CreateBoostController(SimulatedFan fan) => new(DeviceIdOf(fan.LocalId), maxBoostPercent: 50f)
    {
        AcquireHandler = Acquire(fan),
        ReleaseHandler = Release(fan),
        SetBoostHandler = WriteHandler<float>(fan, percent => fan.Percent = percent),
    };

    /// <summary>Takes <paramref name="fan"/> from its firmware. Counts as one write.</summary>
    private Func<CancellationToken, Task> Acquire(SimulatedFan fan) => _ =>
    {
        ThrowIfDisposed();
        fan.IsAuto = false;
        backend.Writes++;
        return Task.CompletedTask;
    };

    /// <summary>Hands <paramref name="fan"/> back to its firmware, unless the firmware already runs it.</summary>
    private Func<CancellationToken, Task> Release(SimulatedFan fan) => _ =>
    {
        ThrowIfDisposed();
        if (!fan.IsAuto)
        {
            fan.IsAuto = true;
            fan.Percent = null;
            fan.Level = null;
            fan.Table = null;
            backend.Writes++;
        }

        return Task.CompletedTask;
    };

    /// <summary>Stores an output written to <paramref name="fan"/>, which the firmware refuses while it runs the fan.</summary>
    private Func<T, CancellationToken, Task> WriteHandler<T>(SimulatedFan fan, Action<T> store) => (value, _) =>
    {
        ThrowIfDisposed();
        if (fan.IsAuto)
        {
            throw new InvalidOperationException($"Fan '{fan.LocalId}' is under firmware control.");
        }

        store(value);
        backend.Writes++;
        return Task.CompletedTask;
    };

    private ValueTask<FirmwareCurveTable> ReadTable(SimulatedFan fan)
    {
        ThrowIfDisposed();
        return ValueTask.FromResult(fan.Table
            ?? throw new InvalidOperationException($"Fan '{fan.LocalId}' has no table; its firmware runs it on its own."));
    }

    private ThermalProfileControl CreateProfileControl() =>
        new(ProfilesId, backend.ThermalProfiles.Select(name => new ThermalProfile(ProfileIdOf(name), name)))
        {
            RefreshHandler = _ => ReadActiveProfile(),
            SelectHandler = (profileId, _) => SelectProfile(profileId),
        };

    private ValueTask<string?> ReadActiveProfile() => ValueTask.FromResult(activeProfileId);

    /// <summary>Switches the firmware to the profile with id <paramref name="profileId"/>. Counts as one write.</summary>
    private Task SelectProfile(string profileId)
    {
        ThrowIfDisposed();
        backend.ActiveThermalProfile = backend.ThermalProfiles.Single(name => ProfileIdOf(name) == profileId);
        backend.Writes++;
        return Task.CompletedTask;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    private static string DeviceIdOf(string localId) => $"{SimulatedBackend.BackendId}:{localId}";

    private static string ProfileIdOf(string name) => DeviceIdOf($"profile/{name.ToLowerInvariant()}");
}
