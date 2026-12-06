using FanControl.Core.Hardware;

namespace FanControl.Hardware.Simulation;

/// <summary>
/// A machine that exists only in memory, for tests, benchmarks and building UI without the hardware. Its readings
/// are whatever the caller sets, and it counts what a real machine would be asked to do.
/// </summary>
public sealed class SimulatedBackend(IReadOnlyList<SimulatedSensor> sensors, IReadOnlyList<SimulatedFan> fans) : IHardwareBackend
{
    public const string BackendId = "sim";

    public string Id => BackendId;

    public IReadOnlyList<SimulatedSensor> Sensors { get; } = sensors;

    public IReadOnlyList<SimulatedFan> Fans { get; } = fans;

    /// <summary>Gets how many times a session read the hardware. The whole machine is one device group.</summary>
    public int Reads { get; internal set; }

    /// <summary>Gets how many duty writes and releases the fans received.</summary>
    public int Writes { get; internal set; }

    public BackendProbe Probe() => BackendProbe.Supported("Simulated hardware is always there.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IHardwareSession>(new SimulatedSession(this));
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
}

/// <summary>A simulated fan.</summary>
/// <param name="localId">The fan's id within the backend; its device id is <c>sim:</c> followed by it.</param>
public sealed class SimulatedFan(string localId)
{
    public string LocalId { get; } = localId;

    public bool IsControllable { get; init; } = true;

    /// <summary>Gets or sets what the tachometer reads now, in RPM. Sessions see it on their next update.</summary>
    public float? Rpm { get; set; }

    /// <summary>Gets the duty the fan was last set to, in percent, or <see langword="null"/> while its firmware controls it.</summary>
    public float? Duty { get; internal set; }
}
