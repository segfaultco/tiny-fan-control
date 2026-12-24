namespace TinyFanControl.Hardware.Framework;

/// <summary>
/// A ChromeOS embedded controller, as Framework laptops have: a memory map to read, and host commands. Protocol:
/// <c>.issue/hw/framework.md</c>.
/// </summary>
internal interface ICrosEc : IDisposable
{
    /// <summary>Fills <paramref name="destination"/> with the memory map's bytes from <paramref name="offset"/>.</summary>
    /// <exception cref="System.ComponentModel.Win32Exception">Thrown when the driver fails.</exception>
    void ReadMemory(int offset, Span<byte> destination);

    /// <summary>Runs a host command.</summary>
    /// <returns>What the controller answered, or <see langword="null"/> when it refused the command.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">Thrown when the driver fails.</exception>
    byte[]? Run(ushort command, byte version, ReadOnlySpan<byte> request);
}
