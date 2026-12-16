using TinyFanControl.Core.Hardware;

namespace TinyFanControl.App;

/// <summary>What finding the machine's fan controls is doing. Values match <c>TinyFanControl.Ipc.DiscoveryStateDto</c>.</summary>
public enum DiscoveryState
{
    /// <summary>Nothing was looked for yet, or the last search was cancelled.</summary>
    Idle = 0,

    /// <summary>Looking: reading what the firmware declares, and whether a profile is validated for this machine.</summary>
    Discovering = 1,

    /// <summary>The candidates are there to test or accept.</summary>
    Ready = 2,

    /// <summary>A candidate's control is being tested; the fans are handed back to their firmware meanwhile.</summary>
    Testing = 3,

    /// <summary>The search failed; <see cref="DiscoveryStatus.Error"/> says why.</summary>
    Failed = 4,
}

/// <summary>What finding the machine's fan controls is doing, and what it found.</summary>
/// <param name="State">What it is doing.</param>
/// <param name="Progress">How far the search or the test is, while one runs.</param>
/// <param name="Candidates">What the last search found, best first.</param>
/// <param name="Notes">What the last search saw that no candidate shows.</param>
/// <param name="LastTest">How the last test went, or <see langword="null"/> when none ran since the search.</param>
/// <param name="AcceptedCandidate">The candidate accepted since the search, or <see langword="null"/>.</param>
/// <param name="Error">Why the last operation failed, or <see langword="null"/>.</param>
public sealed record DiscoveryStatus(
    DiscoveryState State,
    DiscoveryProgress? Progress,
    IReadOnlyList<DiscoveryCandidate> Candidates,
    IReadOnlyList<string> Notes,
    DiscoveryTestOutcome? LastTest,
    int? AcceptedCandidate,
    string? Error)
{
    /// <summary>Gets the status before anything was looked for.</summary>
    public static DiscoveryStatus Initial { get; } = new(DiscoveryState.Idle, null, [], [], null, null, null);
}
