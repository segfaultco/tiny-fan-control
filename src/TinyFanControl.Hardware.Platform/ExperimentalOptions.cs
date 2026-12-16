namespace TinyFanControl.Hardware.Platform;

public sealed record ExperimentalOptions
{
    /// <summary>
    /// Gets whether to open the backend although nobody has tested it on the device. Off by default: a wrong write
    /// could leave a fan too slow.
    /// </summary>
    public bool Experimental { get; init; }
}
