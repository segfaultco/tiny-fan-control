
namespace FanControl.Hardware.Ec.Transport;

/// <summary>Reads the embedded controller's registers the way every reader here does: a register that doesn't answer is
/// missing, never 0.</summary>
internal static class EcRegisters
{
    /// <summary>Reads a register, or gives <see langword="null"/> when the controller doesn't answer.</summary>
    public static byte? TryRead(IEmbeddedController controller, byte register)
    {
        try
        {
            return controller.Read(register);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a 16-bit value that starts at <paramref name="register"/>. Its two bytes are separate reads, so the high byte is
    /// read again after the low one: when it changed in between, the low byte is read once more, to go with the new high
    /// byte.
    /// </summary>
    public static int? TryReadWord(IEmbeddedController controller, byte register, bool bigEndian)
    {
        var (highRegister, lowRegister) = bigEndian
            ? (register, (byte)(register + 1))
            : ((byte)(register + 1), register);

        if (TryRead(controller, highRegister) is not { } high ||
            TryRead(controller, lowRegister) is not { } low ||
            TryRead(controller, highRegister) is not { } highAfter)
        {
            return null;
        }

        if (highAfter != high)
        {
            if (TryRead(controller, lowRegister) is not { } lowAfter)
                return null;

            (high, low) = (highAfter, lowAfter);
        }

        return (high << 8) | low;
    }
}
