using FanControl.Core.Hardware;
using FanControl.Core.Models;

namespace FanControl.App.Hardware;

/// <summary>
/// The open hardware: a session for every registered backend that supports this machine. It reads each session once
/// per tick and hands every fan back to its firmware on the way in and on the way out.
/// </summary>
/// <remarks>
/// Not thread-safe. After <see cref="OpenAsync"/>, its callers take turns through the app; the device lists are safe
/// to read from anywhere.
/// </remarks>
public sealed class HardwareRuntime : IDisposable
{
    private IReadOnlyList<IHardwareBackend> RegisteredBackends { get; }

    // An array, so the per-tick loops over it allocate no enumerator.
    private IHardwareSession[] Sessions { get; set; } = [];

    public HardwareRuntime(IEnumerable<IHardwareBackend> backends)
    {
        ArgumentNullException.ThrowIfNull(backends);

        RegisteredBackends = backends.ToArray();
        if (RegisteredBackends.DistinctBy(backend => backend.Id, StringComparer.OrdinalIgnoreCase).Count() != RegisteredBackends.Count)
            throw new ArgumentException("Two backends share an id, so their device ids could collide.", nameof(backends));
    }

    public IReadOnlyCollection<FanDevice> Fans { get; private set; } = [];

    public IReadOnlyCollection<FanController> FanControllers { get; private set; } = [];

    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; private set; } = [];

    public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles { get; private set; } = [];

    /// <summary>Gets every registered backend and what its probe found, once <see cref="OpenAsync"/> ran.</summary>
    public IReadOnlyCollection<BackendStatus> Backends { get; private set; } = [];

    /// <summary>
    /// Opens every backend whose probe finds its hardware, then releases every fan: a run that crashed may have left
    /// one at a fixed speed.
    /// </summary>
    /// <remarks>A backend that fails to open fails the whole call, and the sessions opened before it are closed.</remarks>
    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (Sessions.Length > 0)
            throw new InvalidOperationException("The hardware is already open.");

        var sessions = new List<IHardwareSession>(RegisteredBackends.Count);
        var statuses = new List<BackendStatus>(RegisteredBackends.Count);
        try
        {
            foreach (var backend in RegisteredBackends)
            {
                var probe = backend.Probe();
                statuses.Add(new BackendStatus(backend.Id, probe));
                if (probe.Result is not ProbeResult.Supported)
                    continue;

                var session = await backend.OpenAsync(cancellationToken).ConfigureAwait(false);
                sessions.Add(session);
                await session.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            sessions.ForEach(session => session.Dispose());
            throw;
        }

        Sessions = [.. sessions];
        Fans = sessions.SelectMany(session => session.Fans).ToArray();
        FanControllers = sessions.SelectMany(session => session.FanControllers).ToArray();
        TemperatureSensors = sessions.SelectMany(session => session.TemperatureSensors).ToArray();
        ThermalProfiles = sessions.SelectMany(session => session.ThermalProfiles).ToArray();
        Backends = statuses;
    }

    /// <summary>Reads the hardware behind the devices in <paramref name="scope"/>: one update per session.</summary>
    public async Task UpdateAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        foreach (var session in Sessions)
        {
            await session.UpdateAsync(scope, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Hands every fan back to its firmware. A session that fails doesn't stop the others.</summary>
    /// <exception cref="AggregateException">Thrown when any session failed to release its fans.</exception>
    public async Task ReleaseAllAsync(CancellationToken cancellationToken = default)
    {
        List<Exception>? failures = null;
        foreach (var session in Sessions)
        {
            try
            {
                await session.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is not null)
            throw new AggregateException("Some fans could not be handed back to their firmware.", failures);
    }

    /// <summary>Closes every session. Safe to call more than once.</summary>
    public void Dispose()
    {
        foreach (var session in Sessions)
        {
            session.Dispose();
        }

        Sessions = [];
    }
}
