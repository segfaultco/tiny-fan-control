namespace TinyFanControl.Hardware.Platform;

/// <remarks>Settable, since the configuration binder that Native AOT needs leaves <c>init</c> properties at their defaults.</remarks>
public sealed record ExperimentalOptions
{
    /// <summary>
    /// Gets whether to open the backend although nobody has tested it on the device. Off by default: a wrong write
    /// could leave a fan too slow.
    /// </summary>
    public bool Experimental { get; set; }
}
