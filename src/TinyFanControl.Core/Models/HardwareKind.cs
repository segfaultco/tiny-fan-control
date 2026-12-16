namespace TinyFanControl.Core.Models;

/// <summary>
/// The kind of hardware a fan or temperature sensor belongs to, so clients can tell a GPU fan from a
/// motherboard fan header at a glance.
/// </summary>
public enum HardwareKind : byte
{
    Other = 0,

    /// <summary>The motherboard and its embedded controllers, including the Super I/O chip that drives fan headers.</summary>
    Motherboard = 1,

    Cpu = 2,

    Gpu = 3,

    /// <summary>A stand-alone cooler or fan controller, such as an AIO pump or a fan hub.</summary>
    Cooler = 4,

    Storage = 5,

    Memory = 6,
}
