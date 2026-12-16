using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Hardware;

/// <summary>
/// The open hardware: a session for every registered backend that supports this machine. It reads each session once
/// per tick and hands every fan back to its firmware on the way in and on the way out.
/// </summary>
/// <remarks>
/// <para>
/// A backend that fails doesn't stop the others; <see cref="Backends"/> tells which one failed, and why.
/// </para>
/// <para>
/// Not thread-safe. After <see cref="OpenAsync"/>, its callers take turns through the app; the device lists are safe
/// to read from anywhere.
/// </para>
/// </remarks>
public sealed class HardwareRuntime : IDisposable
{
    // Arrays, so the per-tick loops over them allocate no enumerator.
    private readonly GuardedBackend[] backends;
    private BackendStatus[] backendStatuses = [];

    public HardwareRuntime(IEnumerable<IHardwareBackend> backends, ILogger<HardwareRuntime>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(backends);

        var registered = backends.ToArray();
        if (registered.DistinctBy(backend => backend.Id, StringComparer.OrdinalIgnoreCase).Count() != registered.Length)
            throw new ArgumentException("Two backends share an id, so their device ids could collide.", nameof(backends));

        this.backends = registered.Select(backend => new GuardedBackend(backend, logger ?? NullLogger<HardwareRuntime>.Instance)).ToArray();
    }

    private FanDevice[] fans = [];
    private TemperatureSensor[] temperatureSensors = [];
    private ThermalProfileControl[] thermalProfiles = [];

    public IReadOnlyCollection<FanDevice> Fans => fans;

    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors => temperatureSensors;

    public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles => thermalProfiles;

    internal FanDevice[] FanArray => fans;
    internal TemperatureSensor[] SensorArray => temperatureSensors;
    internal ThermalProfileControl[] ProfileArray => thermalProfiles;

    /// <summary>Gets every registered backend and how it is doing, as far as <see cref="OpenAsync"/> got.</summary>
    public IReadOnlyCollection<BackendStatus> Backends => backendStatuses;

    private IEnumerable<IHardwareSession> Sessions => backends.Select(backend => backend.Session).OfType<IHardwareSession>();

    /// <summary>
    /// Opens every backend whose probe finds its hardware, and releases its fans: a run that crashed may have left one
    /// at a fixed speed.
    /// </summary>
    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (Sessions.Any())
            throw new InvalidOperationException("The hardware is already open.");

        foreach (var backend in backends)
        {
            await backend.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        CollectDevices();
        RefreshBackendStatuses();
    }

    /// <summary>
    /// Hands the fans of the backend with <paramref name="backendId"/> back to their firmware, closes its session, and
    /// opens it again, e.g. once a profile it opens with was saved. Its devices are new objects afterwards.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when no backend has that id or it could not open again.</exception>
    /// <exception cref="AggregateException">Thrown when a fan could not be handed back; the session stays open.</exception>
    public async Task ReopenAsync(string backendId, CancellationToken cancellationToken = default)
    {
        var backend = backends.FirstOrDefault(candidate => string.Equals(candidate.Id, backendId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No hardware backend is called '{backendId}'.");

        try
        {
            await backend.ReopenAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CollectDevices();
            RefreshBackendStatuses();
        }
    }

    private void CollectDevices()
    {
        fans = Sessions.SelectMany(session => session.Fans).ToArray();
        temperatureSensors = Sessions.SelectMany(session => session.TemperatureSensors).ToArray();
        thermalProfiles = Sessions.SelectMany(session => session.ThermalProfiles).ToArray();
    }

    /// <summary>Reads the hardware behind the devices in <paramref name="scope"/>: one update per session.</summary>
    public async Task UpdateAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        var statusChanged = false;
        foreach (var backend in backends)
        {
            var before = backend.Status;
            await backend.UpdateAsync(scope, cancellationToken).ConfigureAwait(false);
            if (!ReferenceEquals(before, backend.Status))
                statusChanged = true;
        }

        if (statusChanged)
            RefreshBackendStatuses();
    }

    private void RefreshBackendStatuses()
    {
        var count = 0;
        foreach (var backend in backends)
        {
            if (backend.Status is not null) count++;
        }

        if (count == 0)
        {
            backendStatuses = [];
            return;
        }

        var next = new BackendStatus[count];
        var index = 0;
        foreach (var backend in backends)
        {
            if (backend.Status is { } status) next[index++] = status;
        }

        backendStatuses = next;
    }

    /// <summary>Selects the thermal profile with <paramref name="profileId"/>, if a backend has it.</summary>
    public async Task SelectThermalProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        foreach (var backend in backends)
        {
            await backend.SelectThermalProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Hands every fan back to its firmware. One that fails doesn't stop the others.</summary>
    /// <exception cref="AggregateException">Thrown when any fan could not be handed back.</exception>
    public Task ReleaseAllAsync(CancellationToken cancellationToken = default) =>
        FanController.ReleaseAllAsync(Sessions.SelectMany(session => session.FanControllers), cancellationToken);

    /// <summary>Describes the open hardware, for someone to diagnose a problem with. Reads the hardware again.</summary>
    public string Describe() => string.Join('\n', backends.Select(backend => backend.Describe()));

    /// <summary>Closes every session. Safe to call more than once.</summary>
    public void Dispose()
    {
        foreach (var backend in backends)
        {
            backend.Dispose();
        }
    }
}
