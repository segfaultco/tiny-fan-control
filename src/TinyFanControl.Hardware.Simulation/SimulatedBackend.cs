using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.Hardware.Simulation;

/// <summary>
/// A machine that exists only in memory, for tests, benchmarks and building UI without the hardware. Its readings
/// are whatever the caller sets, and it counts what a real machine would be asked to do.
/// </summary>
public sealed class SimulatedBackend(
    IReadOnlyList<SimulatedSensor> sensors,
    IReadOnlyList<SimulatedFan> fans,
    IReadOnlyList<string>? thermalProfiles = null) : IHardwareBackend
{
    public const string BackendId = "sim";

    public string Id => BackendId;

    public IReadOnlyList<SimulatedSensor> Sensors { get; } = sensors;

    public IReadOnlyList<SimulatedFan> Fans { get; } = fans;

    /// <summary>Gets the names of the firmware's thermal profiles; empty when it has none.</summary>
    public IReadOnlyList<string> ThermalProfiles { get; } = thermalProfiles ?? [];

    /// <summary>Gets or sets the name of the profile the firmware runs, or <see langword="null"/>. Sessions read it on their next full update.</summary>
    public string? ActiveThermalProfile { get; set; }

    /// <summary>Gets how many times a session read the hardware. The whole machine is one device group.</summary>
    public int Reads { get; internal set; }

    /// <summary>Gets how many writes the fans and profiles received: acquisitions, outputs, releases, profile switches.</summary>
    public int Writes { get; internal set; }

    public BackendProbe Probe() => BackendProbe.Supported("Simulated hardware is always there.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IHardwareSession>(new SimulatedSession(this));
    }

    /// <summary>
    /// Gets a machine with one fan of every kind, a monitor-only fan, CPU and GPU sensors and three thermal profiles,
    /// for running the service and UI without hardware.
    /// </summary>
    public static SimulatedBackend CreateShowcase()
    {
        var backend = new SimulatedBackend(
            [new SimulatedSensor("cpu", 52f), new SimulatedSensor("gpu", 58f)],
            [
                new SimulatedFan("case") { Control = SimulatedControl.Duty, Rpm = 900f },
                new SimulatedFan("cpu-fan") { Control = SimulatedControl.Levels, Rpm = 1400f },
                new SimulatedFan("gpu-fan") { Control = SimulatedControl.FirmwareCurve, Rpm = 1800f },
                new SimulatedFan("exhaust") { Control = SimulatedControl.Boost, Rpm = 1100f },
                new SimulatedFan("pump") { Control = SimulatedControl.None, Rpm = 2400f },
            ],
            ["Quiet", "Balanced", "Performance"]);
        backend.ActiveThermalProfile = "Balanced";
        return backend;
    }
}

/// <summary>A simulated temperature sensor.</summary>
/// <param name="localId">The sensor's id within the backend; its device id is <c>sim:</c> followed by it.</param>
/// <param name="temperature">The temperature it reads, in °C, or <see langword="null"/> for no reading.</param>
public sealed class SimulatedSensor(string localId, float? temperature)
{
    public string LocalId { get; } = localId;

    /// <summary>Gets or sets what the sensor reads now, in °C. Sessions see it on their next update.</summary>
    public float? Temperature { get; set; } = temperature;

    /// <summary>Gets or sets whether the hardware is asleep, as a laptop's GPU can be.</summary>
    public bool IsAsleep { get; set; }
}

/// <summary>How a simulated fan is driven. <see cref="None"/> is a fan that can only be monitored.</summary>
public enum SimulatedControl { None, Duty, Levels, FirmwareCurve, Boost }

/// <summary>A simulated fan.</summary>
/// <param name="localId">The fan's id within the backend; its device id is <c>sim:</c> followed by it.</param>
public sealed class SimulatedFan(string localId)
{
    public string LocalId { get; } = localId;

    /// <summary>Gets how the fan is driven; <see cref="SimulatedControl.None"/> for a fan that can only be monitored.</summary>
    public SimulatedControl Control { get; init; } = SimulatedControl.Duty;

    /// <summary>Gets or sets what the tachometer reads now, in RPM. Sessions see it on their next update.</summary>
    public float? Rpm { get; set; }

    /// <summary>Gets whether the fan's firmware runs it: until a session acquires it, and again once released.</summary>
    public bool IsAuto { get; internal set; } = true;

    /// <summary>Gets the duty or boost the fan runs, in percent, or <see langword="null"/> while the firmware runs it.</summary>
    public float? Percent { get; internal set; }

    /// <summary>
    /// Gets or sets how many of the next duty writes the fan loses without saying so, as a chip whose bus another
    /// program holds does. A lost write still counts as a write.
    /// </summary>
    public int LostWrites { get; set; }

    /// <summary>Gets the level index last written, or <see langword="null"/> while the firmware runs the fan.</summary>
    public int? Level { get; internal set; }

    /// <summary>Gets the table last uploaded, or <see langword="null"/> while the firmware runs the fan.</summary>
    public FirmwareCurveTable? Table { get; internal set; }
}
