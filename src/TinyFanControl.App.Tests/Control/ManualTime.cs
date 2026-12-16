namespace TinyFanControl.App.Tests.Control;

/// <summary>A clock that only moves when a test advances it, for dwell and timing checks.</summary>
internal sealed class ManualTime : TimeProvider
{
    public long Now { get; private set; }

    public override long GetTimestamp() => Now;

    public void Advance(TimeSpan by) => Now += (long)(by.TotalSeconds * TimestampFrequency);
}
