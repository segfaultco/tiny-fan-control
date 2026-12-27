using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Tests.Hardware;

/// <summary>A backend with one sensor, one fan and one thermal profile, that fails where a test tells it to.</summary>
internal sealed class FakeBackend(string id, ProbeResult probe = ProbeResult.Supported) : IHardwareBackend
{
    public FakeSession? Session { get; private set; }

    public Exception? ProbeFailure { get; init; }

    public Exception? OpenFailure { get; set; }

    /// <summary>Gets what to do when the backend is opened.</summary>
    public Action? Opening { get; init; }

    /// <summary>Gets or sets how the sessions' updates fail.</summary>
    public Exception? UpdateFailure { get; set; }

    public Exception? ReleaseFailure { get; set; }

    public Exception? ProfileFailure { get; set; }

    /// <summary>Gets or sets the kind of hardware its sensor belongs to.</summary>
    public HardwareKind SensorKind { get; set; }

    /// <summary>Gets or sets what its sensor reads.</summary>
    public float SensorTemperature { get; set; } = 40f;

    /// <summary>Gets how many times it was opened.</summary>
    public int Openings { get; private set; }

    /// <summary>Gets the id of what drives its fan, where that isn't the fan's own.</summary>
    public string? ControllerId { get; init; }

    public string Id => id;

    public BackendProbe Probe() => ProbeFailure is null ? new(probe, "Fake.") : throw ProbeFailure;

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        Opening?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        if (OpenFailure is not null)
            throw OpenFailure;

        Openings++;
        Session = new FakeSession(this);
        return Task.FromResult<IHardwareSession>(Session);
    }
}

internal sealed class FakeSession : IHardwareSession
{
    private readonly FakeBackend backend;

    public FakeSession(FakeBackend backend)
    {
        this.backend = backend;
        FanControllers =
        [
            new DutyController(backend.ControllerId ?? $"{backend.Id}:fan")
            {
                ReadBackHandler = _ => ValueTask.FromResult(Duty),
                SetDutyHandler = (duty, _) => Task.FromResult(Duty = duty),
                ReleaseHandler = _ => Release(),
            },
        ];
        Fans = [new FanDevice($"{backend.Id}:fan") { FanController = FanControllers[0], RefreshHandler = _ => ValueTask.FromResult<float?>(1000f) }];
        TemperatureSensors = [new TemperatureSensor($"{backend.Id}:sensor") { HardwareKind = backend.SensorKind, RefreshHandler = _ => ValueTask.FromResult<float?>(backend.SensorTemperature) }];
        ThermalProfiles =
        [
            new ThermalProfileControl($"{backend.Id}:profiles", [new ThermalProfile($"{backend.Id}:profile/quiet", "Quiet")])
            {
                RefreshHandler = _ => ValueTask.FromResult<string?>($"{backend.Id}:profile/quiet"),
                SelectHandler = (profileId, _) => backend.ProfileFailure is null ? Task.FromResult(SelectedProfile = profileId) : throw backend.ProfileFailure,
            },
        ];
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; }

    /// <summary>Gets what the fan was last driven at, or <see langword="null"/> while its firmware runs it.</summary>
    public float? Duty { get; private set; }

    /// <summary>Gets the profile last selected, or <see langword="null"/> once the fan was handed back: some firmware then runs its own again.</summary>
    public string? SelectedProfile { get; private set; }

    public int Updates { get; private set; }

    public int Releases { get; private set; }

    public int Disposals { get; private set; }

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        if (backend.UpdateFailure is not null)
            throw backend.UpdateFailure;

        Updates++;
        return ValueTask.CompletedTask;
    }

    public string Describe() => backend.UpdateFailure is null ? $"The chip of {backend.Id}." : throw backend.UpdateFailure;

    public void Dispose() => Disposals++;

    private Task Release()
    {
        if (backend.ReleaseFailure is not null)
            throw backend.ReleaseFailure;

        Releases++;
        Duty = null;
        SelectedProfile = null;
        return Task.CompletedTask;
    }
}
