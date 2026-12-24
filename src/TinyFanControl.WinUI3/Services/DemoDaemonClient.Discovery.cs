using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TinyFanControl.Ipc;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// The demo laptop: a ThinkPad-like machine with a built-in profile validated for it, whose fan is only monitored until
/// looking offers that profile's control, a made-up test passes, and the user opts in. Nothing here touches hardware.
/// </summary>
public sealed partial class DemoDaemonClient
{
    /// <summary>Reading the firmware's tables takes the service a moment; a little longer here, to be seen.</summary>
    private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TestTime = TimeSpan.FromSeconds(12);

    private const string Laptop = "ThinkPad X1 Carbon Gen 8";
    private const string LaptopCpu = "Intel Core i7-10610U";
    private const string FoundFanId = "ec:fan/0";

    private static readonly DemoSensor[] LaptopSensors =
    [
        new("lhm:temp-cpu", LaptopCpu, HardwareKindDto.Cpu, "CPU Package", 52f, Phase: 0),
        new("lhm:temp-cpu-core", LaptopCpu, HardwareKindDto.Cpu, "Core Max", 54f, Phase: 1),
        new("lhm:temp-battery", Laptop, HardwareKindDto.Motherboard, "Battery", 31f, Phase: 2),
    ];

    private static readonly CurrentSnapshotMessage.BackendDto[] LaptopBackends =
    [
        new("lhm", ProbeResultDto.Supported, "Reads the processor's temperatures; reports no fan on this machine."),
        new("ec", ProbeResultDto.Unsupported, $"Validated on a {Laptop}; the fan is monitored until you test its control and choose to use it."),
    ];

    private static readonly CurrentSnapshotMessage.BackendDto[] AcceptedBackends =
    [
        LaptopBackends[0],
        new("ec", ProbeResultDto.Supported, $"Validated on a {Laptop}; you chose to let TinyFanControl drive the fan."),
    ];

    /// <summary>The speeds the made-up test measures at each level, the last full speed.</summary>
    private static readonly (string Label, float Rpm)[] MeasuredLevels =
    [
        ("0", 0f), ("1", 1840f), ("2", 2310f), ("3", 2690f), ("4", 3050f), ("5", 3420f), ("6", 3760f), ("7", 4120f), ("Full", 5180f),
    ];

    private static readonly DiscoveryCandidateDto[] FoundCandidates =
    [
        new(
            0,
            $"{Laptop} fan control, 9 levels",
            "Validated for this model",
            "Test whether this setting changes the fan speed before using it.",
            (string[])[$"ThinkPad firmware: HFSP 0x2F/8, HSPD 0x84/16, TMP0 0x78/8. Validated on a {Laptop}, firmware N2WET52W (1.42 ); the fan is monitored until you test its control and choose to use it."],
            (string[])
            [
                "Your curves pause, and every fan goes back to its firmware.",
                "TinyFanControl requests full speed, then tries each level until the fan's speed settles. The fan may get loud, or stop for a while at its lowest level.",
                "After at most 12 minutes, if the CPU reaches 95 °C, or when you cancel, TinyFanControl asks the firmware to take over and checks that it did.",
            ],
            "This control is validated for this model and firmware. If the firmware doesn't take over, restart your computer: the service hands the fan back when it starts.",
            "The fan responded to this control in the test.",
            TestPassed: false),
    ];

    private static readonly DiscoveryDto Initial = new(DiscoveryStateDto.Idle, null, [], [], null, null, null);

    private static readonly FanControlDto FoundControl = new(
        ControlKindDto.Levels,
        100f,
        MeasuredLevels.Select(level => new FanLevelDto(level.Label, level.Rpm / MeasuredLevels[^1].Rpm * 100f)).ToArray(),
        [],
        []);

    private DiscoveryDto _discovery = Initial;

    /// <summary>When the last search or test started, or null: none has yet, or its state was set for a snapshot and stays as it is.</summary>
    private long? _runStartedAt;
    private int _testing;

    private bool IsSearchingOrTesting => _runStartedAt is not null && _discovery.State is DiscoveryStateDto.Discovering or DiscoveryStateDto.Testing;

    public Task<CurrentSnapshotMessage> StartDiscoveryAsync(CancellationToken cancellationToken) => RunDiscoveryAsync(() =>
    {
        RequireIdle();
        _discovery = Initial with { State = DiscoveryStateDto.Discovering };
        _runStartedAt = Environment.TickCount64;
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken) => RunDiscoveryAsync(() =>
    {
        RequireIdle();
        Candidate(candidate);

        _testing = candidate;
        _discovery = _discovery with { State = DiscoveryStateDto.Testing, Progress = null, LastTest = null, Error = null };
        _runStartedAt = Environment.TickCount64;
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken) => RunDiscoveryAsync(() =>
    {
        RequireIdle();
        var found = Candidate(candidate);
        if (!found.TestPassed) throw new DaemonException("This candidate's control hasn't passed a test yet.");

        _fans.RemoveAll(fan => fan.Id == FoundFanId);
        _fans.Add(new(FoundFanId, Laptop, HardwareKindDto.Motherboard, "Fan", FoundControl, MeasuredLevels[^1].Rpm));
        _backends = AcceptedBackends;
        _discovery = _discovery with { AcceptedCandidate = candidate, Error = null };
    }, cancellationToken);

    public Task<CurrentSnapshotMessage> CancelDiscoveryAsync(CancellationToken cancellationToken) => RunDiscoveryAsync(() =>
    {
        if (!IsSearchingOrTesting) return;

        _discovery = _discovery.State == DiscoveryStateDto.Discovering
            ? Initial
            : _discovery with { State = DiscoveryStateDto.Ready, Progress = null, Error = "The test was cancelled." };
    }, cancellationToken);

    /// <summary>
    /// Debug snapshots only: shows looking for fan controls in one state, held there. One of idle, discovering, ready,
    /// empty (nothing found), testing, passed, failed, handedback (failed, and the fan not seen back under its firmware),
    /// error (the search failed) and accepted.
    /// </summary>
    internal void DebugSetDiscovery(string state)
    {
        lock (_gate)
        {
            _runStartedAt = null;
            var ready = Initial with { State = DiscoveryStateDto.Ready, Candidates = FoundCandidates };
            _discovery = state.ToLowerInvariant() switch
            {
                "discovering" => Initial with
                {
                    State = DiscoveryStateDto.Discovering,
                    Progress = new("Firmware", 0f, "Reading what the firmware declares", false),
                },
                "ready" or "consent" => ready,
                "empty" => ready with
                {
                    Candidates = Array.Empty<DiscoveryCandidateDto>(),
                    Notes = (string[])
                    [
                        "ThinkPad firmware: HFSP 0x2F/8, HSPD 0x84/16. Not validated on a ThinkPad X1 Carbon Gen 8, firmware N2WET52W (1.42 ) yet, so the embedded controller stays closed.",
                        "The firmware declares 46 embedded controller fields; 16-bit fields that could hold a speed: HSPD (0x84).",
                        "Firmware evidence: a possible mode byte at HFSP (0x2F); the firmware's code writes 0x07, 0x80 to it and compares it with 0x40.",
                        "TinyFanControl opens the embedded controller only with a profile validated on this model and firmware. Save diagnostics to share this evidence.",
                    ],
                },
                "testing" => ready with
                {
                    State = DiscoveryStateDto.Testing,
                    Progress = new("Test", 0.48f, "Measuring level 3", true),
                },
                "passed" or "accepted" => Passed(ready),
                "failed" => ready with
                {
                    LastTest = new(0, false, $"The fan stayed near {2510:N0}\u00A0RPM for 10 seconds after the full speed request.", [], true),
                },
                "handedback" => ready with
                {
                    LastTest = new(0, false, "The test failed: the embedded controller didn't answer within 100 ms.", (DiscoveryLevelSpeedDto[])[new("Full", 5180f)], false),
                },
                "error" => Initial with
                {
                    State = DiscoveryStateDto.Failed,
                    Error = "The firmware's tables couldn't be read.",
                },
                _ => Initial,
            };
        }
    }

    /// <summary>Brings a search or a test that runs up to now: how far it is, or its outcome when its time is up.</summary>
    private void MoveDiscoveryOn()
    {
        if (!IsSearchingOrTesting || _runStartedAt is not { } startedAt) return;

        var testing = _discovery.State == DiscoveryStateDto.Testing;
        var done = (float)((Environment.TickCount64 - startedAt) / (testing ? TestTime : SearchTime).TotalMilliseconds);
        _discovery = done < 1f ? _discovery with { Progress = testing ? TestProgress(done) : SearchProgress(done) }
            : testing ? Passed(_discovery)
            : _discovery with { State = DiscoveryStateDto.Ready, Progress = null, Candidates = FoundCandidates };
    }

    /// <summary>The same words as the service's search.</summary>
    private static DiscoveryProgressDto SearchProgress(float done) => new("Firmware", done, "Reading what the firmware declares", false);

    /// <summary>The same steps, in the same words, as the service's test.</summary>
    private static DiscoveryProgressDto TestProgress(float done) => done switch
    {
        < 0.1f => new("Test", done, "Reading the fan's speed before the test", false),
        < 0.25f => new("Test", done, "Running the fan at full speed", true),
        _ => new("Test", done, $"Measuring level {MeasuredLevels[Math.Min((int)((done - 0.25f) / 0.75f * MeasuredLevels.Length), MeasuredLevels.Length - 1)].Label}", true),
    };

    private DiscoveryDto Passed(DiscoveryDto status) => status with
    {
        State = DiscoveryStateDto.Ready,
        Progress = null,
        Candidates = (DiscoveryCandidateDto[])[.. status.Candidates.Select(found => found.Index == _testing ? found with { TestPassed = true } : found)],
        LastTest = new(
            _testing,
            true,
            $"The fan went from {2510:N0}\u00A0RPM to {MeasuredLevels[^1].Rpm:N0}\u00A0RPM at full speed. The test measured each of its {MeasuredLevels.Length} levels.",
            MeasuredLevels.Select(level => new DiscoveryLevelSpeedDto(level.Label, level.Rpm)).ToArray(),
            true),
    };

    private Task<CurrentSnapshotMessage> RunDiscoveryAsync(Action change, CancellationToken cancellationToken) => RunAsync(() =>
    {
        if (!_isLaptop) throw new DaemonException("This service can't look for fan controls on this machine.");

        change();
    }, cancellationToken);

    private void RequireIdle()
    {
        if (_headerCheck.State == HeaderCheckStateDto.Checking)
            throw new DaemonException("The fan headers are being checked; wait for the check to end, or cancel it.");

        if (IsSearchingOrTesting)
            throw new DaemonException("A search or a test of fan controls is running; wait for it to end, or cancel it.");
    }

    private DiscoveryCandidateDto Candidate(int index)
    {
        if (_discovery.State != DiscoveryStateDto.Ready) throw new DaemonException("No fan controls were found yet: look for them first.");

        return _discovery.Candidates.FirstOrDefault(found => found.Index == index)
            ?? throw new DaemonException("The last search found no such candidate.");
    }
}
