namespace TinyFanControl.Hardware.Framework;

/// <summary>
/// A ChromeOS embedded controller, as Framework laptops have: a memory map to read, and host commands. Protocol:
/// <c>.issue/hw/framework.md</c>.
/// </summary>
internal interface ICrosEc : IDisposable
{
    /// <summary>Reads <paramref name="length"/> bytes of the memory map, from <paramref name="offset"/>.</summary>
    /// <exception cref="System.ComponentModel.Win32Exception">Thrown when the driver fails.</exception>
    byte[] ReadMemory(int offset, int length);

    /// <summary>Reads <paramref name="destination"/>.Length bytes of the memory map into <paramref name="destination"/> without allocating.</summary>
    void ReadMemory(int offset, Span<byte> destination) => ReadMemory(offset, destination.Length).CopyTo(destination);

    /// <summary>Runs a host command.</summary>
    /// <returns>What the controller answered, or <see langword="null"/> when it refused the command.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">Thrown when the driver fails.</exception>
    byte[]? Run(ushort command, byte version, ReadOnlySpan<byte> request);
}
