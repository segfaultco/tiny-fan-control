using FanControl.Core.Hardware;
using FanControl.Core.Models;

namespace FanControl.Hardware.Simulation;

internal sealed class SimulatedSession : IHardwareSession
{
    private readonly SimulatedBackend backend;

    /// <summary>What the last update read, by index into the backend's sensors and fans.</summary>
    private readonly float?[] temperatures;
    private readonly float?[] rpms;

    private bool disposed;

    public SimulatedSession(SimulatedBackend backend)
    {
        this.backend = backend;
        temperatures = new float?[backend.Sensors.Count];
        rpms = new float?[backend.Fans.Count];

        TemperatureSensors = backend.Sensors.Select((sensor, index) => new TemperatureSensor(DeviceIdOf(sensor.LocalId))
        {
            Name = sensor.LocalId,
            HardwareName = "Simulation",
            RefreshHandler = _ => ValueTask.FromResult(temperatures[index]),
        }).ToArray();

        Fans = backend.Fans.Select((fan, index) => new FanDevice(DeviceIdOf(fan.LocalId))
        {
            Name = fan.LocalId,
            HardwareName = "Simulation",
            FanController = fan.IsControllable ? CreateController(fan) : null,
            RefreshHandler = _ => ValueTask.FromResult(rpms[index]),
        }).ToArray();

        FanControllers = Fans.Select(fan => fan.FanController).OfType<FanController>().ToArray();
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles => [];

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
            if (scope.Includes(Fans[index].Id))
            {
                rpms[index] = backend.Fans[index].Rpm;
                read = true;
            }
        }

        if (read)
        {
            backend.Reads++;
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask ReleaseAllAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var controller in FanControllers)
        {
            await controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => disposed = true;

    private DutyController CreateController(SimulatedFan fan) => new(DeviceIdOf(fan.LocalId))
    {
        Name = fan.LocalId,
        SetDutyHandler = (speed, _) =>
        {
            fan.Duty = speed;
            backend.Writes++;
            return Task.CompletedTask;
        },
        ReleaseHandler = _ =>
        {
            Release(fan);
            return Task.CompletedTask;
        },
    };

    /// <summary>Hands <paramref name="fan"/> back to its firmware, unless the firmware already has it.</summary>
    private void Release(SimulatedFan fan)
    {
        if (fan.Duty is not null)
        {
            fan.Duty = null;
            backend.Writes++;
        }
    }

    private static string DeviceIdOf(string localId) => $"{SimulatedBackend.BackendId}:{localId}";
}
