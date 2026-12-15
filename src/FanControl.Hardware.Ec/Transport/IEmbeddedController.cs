namespace FanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's 256 bytes of registers.</summary>
/// <remarks>A register that doesn't answer in time throws <see cref="TimeoutException"/>.</remarks>
internal interface IEmbeddedController : IDisposable
{
    byte Read(byte register);

    /// <summary>Reads two registers, one right after the other, which costs less than two reads.</summary>
    (byte First, byte Second) Read(byte first, byte second);

    void Write(byte register, byte value);
}
