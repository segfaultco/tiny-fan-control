namespace TinyFanControl.Hardware.Tests.Lhm;

/// <summary>A clock that only moves when a test advances it.</summary>
internal sealed class ManualTime : TimeProvider
{
    private long now;

    public override long GetTimestamp() => now;

    public void Advance(TimeSpan by) => now += (long)(by.TotalSeconds * TimestampFrequency);
}
