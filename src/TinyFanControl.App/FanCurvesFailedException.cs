namespace TinyFanControl.App;

/// <summary>
/// Some fan curves failed during a tick, or some fans could not be handed back to their firmware. The fans of a failed
/// curve were handed back as far as that works, the other curves ran, and the next tick tries again.
/// </summary>
public sealed class FanCurvesFailedException(IEnumerable<Exception> failures)
    : AggregateException("Some fan curves failed, or some fans could not be handed back to their firmware.", failures);
