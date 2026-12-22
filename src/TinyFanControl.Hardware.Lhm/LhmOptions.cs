namespace TinyFanControl.Hardware.Lhm;

/// <summary>
/// The LibreHardwareMonitor hardware groups a session opens. A group costs memory and startup time even when no curve
/// uses it; the costs below were measured on a laptop with an NVIDIA GPU and no USB fan controller.
/// </summary>
/// <remarks>Settable, since the configuration binder that Native AOT needs leaves <c>init</c> properties at their defaults.</remarks>
public sealed record LhmOptions
{
    /// <summary>Gets a value indicating whether to open the motherboard's Super I/O chip, where desktop fan headers are.</summary>
    public bool Motherboard { get; set; } = true;

    /// <summary>Gets a value indicating whether to open the CPU's temperature sensors.</summary>
    public bool Cpu { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether to open GPU temperatures and fans. Loading the vendor libraries costs about
    /// 16 MB of private memory and wakes a sleeping laptop GPU at startup (about 1 s).
    /// </summary>
    public bool Gpu { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether to scan USB for fan controllers and AIO coolers: about 2 MB, even when none is
    /// found.
    /// </summary>
    public bool Controller { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether to drive Radeon GPU fans through AMD's ADLX, on the GPUs whose driver tunes their
    /// fan there and ignores the writes LibreHardwareMonitor makes, such as RDNA 4's. Off, ADLX isn't even loaded,
    /// and LibreHardwareMonitor's own fan control is offered, as it was before.
    /// </summary>
    /// <remarks>
    /// On by default although only an RX 9070 XT was tried, as GPU fans through LibreHardwareMonitor are: the GPU's
    /// firmware still throttles a GPU that gets too hot, and a curve's speed never goes below the GPU's own minimum.
    /// </remarks>
    public bool Adlx { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether to read the temperatures of Intel and Zen CPUs and of an NVIDIA GPU directly, instead
    /// of having LibreHardwareMonitor update the whole chip for them. A chip that doesn't read the same both ways when it is
    /// opened stays with LibreHardwareMonitor.
    /// </summary>
    public bool DirectReads { get; set; } = true;
}
