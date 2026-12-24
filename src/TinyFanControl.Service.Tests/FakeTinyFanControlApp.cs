using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Models;

namespace TinyFanControl.Service.Tests;

/// <summary>
/// An app that only counts the calls the service makes; <see cref="CurvesFail"/> makes every apply fail, and
/// <see cref="RequestFailure"/> is how every client's request fails.
/// </summary>
internal sealed class FakeTinyFanControlApp : ITinyFanControlApp
{
    public bool CurvesFail { get; set; }

    public Exception RequestFailure { get; set; } = new NotSupportedException();

    /// <summary>How describing the hardware fails, if it does.</summary>
    public Exception? DescribeFailure { get; set; }

    /// <summary>Gets or sets what each tick waits for, if anything.</summary>
    public Task? Tick { get; set; }

    /// <summary>Gets what to call as each tick starts, if anything.</summary>
    public Action? Ticking { get; init; }

    public TimeSpan NextTickDelay { get; init; } = TimeSpan.FromMilliseconds(FanCurve.DefaultProbeIntervalMs);

    public event Action? WakeRequested;

    /// <summary>Gets what wakes the daemon, or null while none listens.</summary>
    public Action? Wake => WakeRequested;

    public IReadOnlyCollection<FanDevice> Fans { get; } = Array.Empty<FanDevice>();
    public IReadOnlyCollection<FanCurve> FanCurves { get; } = Array.Empty<FanCurve>();
    public IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; } = Array.Empty<TemperatureSensor>();
    public IReadOnlyCollection<ThermalProfileControl> ThermalProfiles { get; } = Array.Empty<ThermalProfileControl>();
    public IReadOnlyCollection<BackendStatus> Backends { get; init; } = Array.Empty<BackendStatus>();

    public int InitCallCount { get; private set; }
    public int RefreshCallCount { get; private set; }
    public int ApplyCurvesCallCount { get; private set; }
    public int SuspendCallCount { get; private set; }
    public int ResumeCallCount { get; private set; }
    public int StopCallCount { get; private set; }

    public Task<FanCurve> SaveFanCurveAsync(FanCurveDefinition definition, CancellationToken cancellationToken = default) =>
        Task.FromException<FanCurve>(RequestFailure);

    public Task DeleteFanCurveAsync(Guid curveId, CancellationToken cancellationToken = default) =>
        Task.FromException(RequestFailure);

    public FanMode GetFanMode(string fanId) => FanMode.Curve;

    public Task SetFanModeAsync(string fanId, FanMode mode, CancellationToken cancellationToken = default) =>
        Task.FromException(RequestFailure);

    public Task SetThermalProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
        Task.FromException(RequestFailure);

    public string? IdentifiedFanId { get; private set; }

    public Task IdentifyFanAsync(string? fanId, CancellationToken cancellationToken = default)
    {
        IdentifiedFanId = fanId;
        return Task.CompletedTask;
    }

    /// <summary>Gets the last 30 s each device reports, by id; a device not in it has none.</summary>
    public Dictionary<string, float?[]> Recent { get; } = new(StringComparer.OrdinalIgnoreCase);

    public float?[] RecentReadings(string deviceId) => Recent.GetValueOrDefault(deviceId, []);

    /// <summary>Gets or sets what discovery shows; null where the service can't look.</summary>
    public DiscoveryStatus? Discovery { get; set; }

    /// <summary>Gets the discovery calls, e.g. <c>start</c>, <c>test 2</c>, <c>accept 1</c> or <c>cancel</c>.</summary>
    public List<string> DiscoveryCalls { get; } = [];

    public Task StartDiscoveryAsync(CancellationToken cancellationToken = default) => Discovered("start");

    public Task TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken = default) => Discovered($"test {candidate}");

    public Task AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken = default) => Discovered($"accept {candidate}");

    public Task CancelDiscoveryAsync(CancellationToken cancellationToken = default) => Discovered("cancel");

    public HeaderCheckStatus HeaderCheck { get; set; } = HeaderCheckStatus.Initial;

    /// <summary>The header check calls, in order: "start" or "cancel".</summary>
    public List<string> HeaderCheckCalls { get; } = [];

    public Task StartHeaderCheckAsync(CancellationToken cancellationToken = default)
    {
        HeaderCheckCalls.Add("start");
        return Task.CompletedTask;
    }

    public Task CancelHeaderCheckAsync(CancellationToken cancellationToken = default)
    {
        HeaderCheckCalls.Add("cancel");
        return Task.CompletedTask;
    }

    public Task<string> DescribeHardwareAsync(CancellationToken cancellationToken = default) =>
        DescribeFailure is null ? Task.FromResult("A fake chip.") : Task.FromException<string>(DescribeFailure);

    public Task InitAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        InitCallCount++;
        return Task.CompletedTask;
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RefreshCallCount++;
        return ApplyCurves();
    }

    public Task ApplyCurvesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyCurvesCallCount++;
        return ApplyCurves();
    }

    public Task SuspendAsync(CancellationToken cancellationToken = default)
    {
        SuspendCallCount++;
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        ResumeCallCount++;
        return ApplyCurves();
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        StopCallCount++;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }

    /// <summary>Records a discovery call; with no discovery, it fails as the real app does.</summary>
    private Task Discovered(string call)
    {
        if (Discovery is null)
            return Task.FromException(new InvalidOperationException("This service can't look for fan controls on this machine."));

        DiscoveryCalls.Add(call);
        return Task.CompletedTask;
    }

    private Task ApplyCurves()
    {
        Ticking?.Invoke();
        return Tick ?? (
            CurvesFail ? Task.FromException(new FanCurvesFailedException([new InvalidOperationException("No reading.")])) : Task.CompletedTask);
    }
}
