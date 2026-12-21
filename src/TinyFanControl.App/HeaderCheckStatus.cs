namespace TinyFanControl.App;

/// <summary>What checking the fan headers is doing. Values match <c>TinyFanControl.Ipc.HeaderCheckStateDto</c>.</summary>
public enum HeaderCheckState
{
    /// <summary>No check ran since the service started.</summary>
    Idle = 0,

    /// <summary>The headers are being run at full speed, one at a time.</summary>
    Checking = 1,

    /// <summary>The last check ended: <see cref="HeaderCheckStatus.Fans"/> holds what it found.</summary>
    Done = 2,
}

/// <summary>What the check found on one header. Values match <c>TinyFanControl.Ipc.HeaderCheckOutcomeDto</c>.</summary>
public enum HeaderCheckOutcome
{
    /// <summary>Its turn hasn't come yet.</summary>
    Waiting = 0,

    /// <summary>It runs at full speed now.</summary>
    Checking = 1,

    /// <summary>It reported a speed once driven: a fan is plugged in, and it had only stopped.</summary>
    Spins = 2,

    /// <summary>
    /// It reported no speed at full duty: nothing is plugged in, a fan without a speed wire is, or the board's firmware
    /// doesn't let the duty through.
    /// </summary>
    NoSpeedSignal = 3,

    /// <summary>The check ended before its turn, failed on it, or gave its fan to a client that identifies one.</summary>
    NotChecked = 4,
}

/// <param name="FanId">The fan, as the hardware reports it.</param>
/// <param name="Outcome">What the check found.</param>
public sealed record HeaderCheckResult(string FanId, HeaderCheckOutcome Outcome);

/// <summary>What checking the fan headers is doing, and what the last check found.</summary>
/// <param name="State">What it is doing.</param>
/// <param name="Fans">The headers checked or to check, in the order of the check. Fans that turned when it started aren't in it.</param>
public sealed record HeaderCheckStatus(HeaderCheckState State, IReadOnlyList<HeaderCheckResult> Fans)
{
    /// <summary>Gets the status before any check ran.</summary>
    public static HeaderCheckStatus Initial { get; } = new(HeaderCheckState.Idle, []);
}
