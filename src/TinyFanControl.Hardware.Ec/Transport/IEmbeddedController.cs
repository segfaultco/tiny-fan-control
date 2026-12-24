namespace TinyFanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's 256 bytes of registers.</summary>
/// <remarks>A register that doesn't answer in time throws <see cref="TimeoutException"/>, unless said otherwise.</remarks>
internal interface IEmbeddedController : IDisposable
{
    byte Read(byte register);

    /// <summary>
    /// Reads as many of the requested registers as possible in one uninterrupted transaction.
    /// </summary>
    /// <param name="registers">The registers, in the order they are read.</param>
    /// <param name="values">Where their values go, as many as there are registers.</param>
    /// <returns>The number of consecutive values read, at least one for a nonempty request.</returns>
    /// <exception cref="TimeoutException">The first register didn't answer or the bus was unavailable.</exception>
    int ReadBatch(ReadOnlySpan<byte> registers, Span<byte?> values);

    /// <summary>
    /// Writes <paramref name="value"/> to <paramref name="register"/> and reads it back in one bus transaction. There is no
    /// write without the read: the controller can lose one and not say so.
    /// </summary>
    /// <returns>What the register holds after the write.</returns>
    byte WriteAndReadBack(byte register, byte value);
}
