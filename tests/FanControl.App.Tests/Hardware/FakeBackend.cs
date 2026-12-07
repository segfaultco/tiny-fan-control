using FanControl.Core.Hardware;
using FanControl.Core.Models;

namespace FanControl.App.Tests.Hardware;

/// <summary>A backend with one fan controller that counts what is asked of its session, or fails to open.</summary>
internal sealed class FakeBackend(
    string id,
    ProbeResult probe = ProbeResult.Supported,
    Exception? openFailure = null) : IHardwareBackend
{
    public FakeSession? Session { get; private set; }

    public string Id => id;

    public BackendProbe Probe() => new(probe, "Fake.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        if (openFailure is not null)
            throw openFailure;

        Session = new FakeSession(id);
        return Task.FromResult<IHardwareSession>(Session);
    }
}

internal sealed class FakeSession : IHardwareSession
{
    public FakeSession(string backendId) =>
        FanControllers = [new DutyController($"{backendId}:fan") { ReleaseHandler = _ => Release() }];

    public IReadOnlyList<FanDevice> Fans => [];

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors => [];

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles => [];

    public int Updates { get; private set; }

    public int Releases { get; private set; }

    public int Disposals { get; private set; }

    public Exception? ReleaseFailure { get; set; }

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        Updates++;
        return ValueTask.CompletedTask;
    }

    public void Dispose() => Disposals++;

    private Task Release()
    {
        if (ReleaseFailure is not null)
            throw ReleaseFailure;

        Releases++;
        return Task.CompletedTask;
    }
}
