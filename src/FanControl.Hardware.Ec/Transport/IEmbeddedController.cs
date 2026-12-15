namespace FanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's 256 bytes of registers.</summary>
/// <remarks>A register that doesn't answer in time throws <see cref="TimeoutException"/>, unless said otherwise.</remarks>
internal interface IEmbeddedController : IDisposable
{
    byte Read(byte register);

    /// <summary>
    /// Reads <paramref name="registers"/> one right after the other, which costs less than reading each by itself. One that
    /// doesn't answer gives <see langword="null"/>, and the others are still read.
    /// </summary>
    /// <param name="registers">The registers, in the order they are read.</param>
    /// <param name="values">Where their values go, as many as there are registers.</param>
    void TryRead(ReadOnlySpan<byte> registers, Span<byte?> values);

    void Write(byte register, byte value);
}
