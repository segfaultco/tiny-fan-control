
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
    /// Reads a 16-bit value that starts at <paramref name="register"/>. Its two bytes are separate reads, so the low byte
    /// counts only between two reads of the high one that agree: when the value changed in between, they are read again.
    /// </summary>
    /// <param name="last">
    /// What it read last time, for a value that is read over and over. Its high byte stands in for the first read, which
    /// saves that one for as long as the byte stays the same.
    /// </param>
    public static int? TryReadWord(IEmbeddedController controller, byte register, bool bigEndian, int? last = null)
    {
        var next = (byte)(register + 1);
        var (highRegister, lowRegister) = bigEndian ? (register, next) : (next, register);
        try
        {
            var before = last >> 8 ?? controller.Read(highRegister);
            var (low, high) = TryReadPair(controller, lowRegister, highRegister);
            if (high is not null && high != before)
            {
                before = high.Value;
                (low, high) = TryReadPair(controller, lowRegister, highRegister);
                if (high != before)
                    low = controller.Read(lowRegister);
            }

            return (high << 8) | low;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private static (byte? First, byte? Second) TryReadPair(IEmbeddedController controller, byte first, byte second)
    {
        Span<byte?> values = [null, null];
        controller.TryRead([first, second], values);
        return (values[0], values[1]);
    }
}
