namespace TinyFanControl.Core.Hardware;

/// <summary>
/// Finds a machine's fan on hardware that no backend knows: where its speed, its control and its temperatures are, with
/// the evidence for each, and tests a control before anything drives the fan through it.
/// </summary>
/// <remarks>
/// <para>
/// Finding only reads. A test writes, but only to a control the firmware's own code gives evidence for, only values the
/// candidate names, and attempts to restore firmware control even if the test fails or is cancelled.
/// </para>
/// <para>
/// Nothing else may drive the fan while a test runs: release every fan the backends drive first. Not thread-safe: one
/// call at a time, each after the one before has finished.
/// </para>
/// </remarks>
public interface IFanDiscovery
{
    /// <summary>
    /// Reads what the firmware declares and proposes the fan controls that may be tested on this machine: one validated
    /// for it, or the profile its user made, or else those the firmware's own code points to. Writes nothing. Replaces the
    /// candidates of an earlier call.
    /// </summary>
    /// <param name="progress">Told what is being done, if not <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    Task<DiscoveryReport> DiscoverAsync(IProgress<DiscoveryProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Tests a candidate as its <see cref="DiscoveryCandidate.TestSteps"/> say: requests full speed, checks for a rise,
    /// measures each level, then reports whether firmware control was restored.
    /// </summary>
    /// <param name="candidate">The candidate's <see cref="DiscoveryCandidate.Index"/>.</param>
    /// <param name="referenceTemperature">A temperature that follows the CPU's work, such as its package temperature, or
    /// <see langword="null"/> when there is none. A test writes nothing without one, and ends when it gets too high.</param>
    /// <param name="progress">Told what is being done, if not <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the test. A failed restoration still returns an outcome.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when there is no such candidate.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the candidate may no longer be tested.</exception>
    Task<DiscoveryTestOutcome> TestAsync(
        int candidate,
        Func<CancellationToken, ValueTask<float?>> referenceTemperature,
        IProgress<DiscoveryProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>Saves a candidate whose test passed, for its backend to drive the fan through once it opens again.</summary>
    /// <param name="candidate">The candidate's <see cref="DiscoveryCandidate.Index"/>.</param>
    /// <returns>The id of the backend to open again, so that it finds what was saved.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when there is no such candidate.</exception>
    /// <exception cref="InvalidOperationException">Thrown when its test hasn't passed, or it may no longer be used.</exception>
    string Accept(int candidate);
}

/// <summary>What discovery is doing.</summary>
/// <param name="Phase">The step, e.g. "Firmware", "Idle", "Load", "Cool-down" or "Test".</param>
/// <param name="Fraction">How much of the whole call is done, from 0 to 1.</param>
/// <param name="Text">One line for people.</param>
/// <param name="Writing">Whether it writes to the fan's control now; until then a test only reads.</param>
public sealed record DiscoveryProgress(string Phase, float Fraction, string Text, bool Writing = false);

/// <summary>What discovery found.</summary>
/// <param name="Candidates">The candidates, best first.</param>
/// <param name="Notes">What it saw that no candidate shows, such as why it found none.</param>
public sealed record DiscoveryReport(IReadOnlyList<DiscoveryCandidate> Candidates, IReadOnlyList<string> Notes);

/// <summary>A fan control that may be tested, and used once its test passed. Every text is for people, as it is.</summary>
/// <param name="Index">What <see cref="IFanDiscovery.TestAsync"/> and <see cref="IFanDiscovery.Accept"/> take.</param>
/// <param name="Summary">One line that names it.</param>
/// <param name="Kind">Where it comes from, in two or three words, e.g. "Found in the firmware".</param>
/// <param name="Explanation">What testing it means, before its test passed.</param>
/// <param name="Evidence">Why it is proposed, one fact a line.</param>
/// <param name="TestSteps">What its test does, in order, for people to agree to before it runs.</param>
/// <param name="Caution">What the test risks, and what to do if the firmware doesn't take the fan back.</param>
/// <param name="OnAccept">What using it does, once its test passed.</param>
/// <param name="TestPassed">Whether a test of it passed since the search, so that it may be used.</param>
public sealed record DiscoveryCandidate(
    int Index,
    string Summary,
    string Kind,
    string Explanation,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> TestSteps,
    string Caution,
    string OnAccept,
    bool TestPassed = false);

/// <summary>How a test went.</summary>
/// <param name="Candidate">The candidate tested.</param>
/// <param name="Passed">Whether the fan's speed followed the control.</param>
/// <param name="Summary">What happened, for people.</param>
/// <param name="Levels">The speed measured at each level written, in the order written.</param>
/// <param name="HandedBack">Whether the fan was seen back under the firmware's control at the end.</param>
public sealed record DiscoveryTestOutcome(
    int Candidate,
    bool Passed,
    string Summary,
    IReadOnlyList<DiscoveryLevelSpeed> Levels,
    bool HandedBack);

/// <param name="Label">The level, as the candidate calls it.</param>
/// <param name="Rpm">The speed it gave, or <see langword="null"/> when it couldn't be read.</param>
public sealed record DiscoveryLevelSpeed(string Label, float? Rpm);
