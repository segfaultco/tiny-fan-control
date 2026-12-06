namespace FanControl.App.Abstractions;

/// <summary>
/// Some fan curves failed during a tick. Their fans were handed back to their firmware, and the other curves ran.
/// </summary>
public sealed class FanCurvesFailedException(IEnumerable<Exception> failures)
    : AggregateException("Some fan curves failed; their fans are back under firmware control.", failures);
