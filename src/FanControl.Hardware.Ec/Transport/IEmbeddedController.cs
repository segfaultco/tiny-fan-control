namespace FanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's 256 bytes of registers.</summary>
/// <remarks>A register that doesn't answer in time throws <see cref="TimeoutException"/>.</remarks>
internal interface IEmbeddedController : IDisposable
{
    byte Read(byte register);

    void Write(byte register, byte value);
}
