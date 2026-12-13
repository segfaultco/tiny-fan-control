using FanControl.Hardware.Ec.Transport;

namespace FanControl.Hardware.Ec.Profiles;

/// <summary>
/// The only way anything is written to the embedded controller: a value the control names, to its register, then read
/// back.
/// </summary>
internal sealed class EcControlWriter(IEmbeddedController controller, EcFanControl control)
{
    private readonly IReadOnlySet<byte> allowed = control.AllowedValues;

    public EcFanControl Control { get; } = control;

    /// <exception cref="InvalidOperationException">
    /// Thrown when the control doesn't name the value, or when the controller doesn't keep it after a second write.
    /// </exception>
    public void Write(byte value)
    {
        if (!allowed.Contains(value))
            throw new InvalidOperationException($"The profile doesn't let 0x{value:X2} be written to the embedded controller.");

        var register = Control.Register;
        byte kept = 0;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            controller.Write(register, value);
            kept = controller.Read(register);
            if (kept == value)
                return;
        }

        throw new InvalidOperationException(
            $"The embedded controller kept 0x{kept:X2} in register 0x{register:X2} instead of 0x{value:X2}.");
    }
}
