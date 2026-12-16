namespace TinyFanControl.Hardware.Ec.Transport;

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

    /// <summary>Independent readings survive an interruption. Only a register that doesn't answer is missing.</summary>
    public static void TryRead(IEmbeddedController controller, ReadOnlySpan<byte> registers, Span<byte?> values)
    {
        for (var done = 0; done < registers.Length;)
        {
            try
            {
                done += controller.ReadBatch(registers[done..], values[done..]);
            }
            catch (TimeoutException)
            {
                values[done++] = null;
            }
        }
    }

    /// <summary>
    /// Accepts the low byte only between two matching high bytes in the same transaction. The high byte may have
    /// changed and come back since the previous sample, so every attempt reads all three bytes afresh.
    /// </summary>
    public static int? TryReadWord(IEmbeddedController controller, byte register, bool bigEndian)
    {
        const int attempts = 3;
        var next = (byte)(register + 1);
        var (high, low) = bigEndian ? (register, next) : (next, register);
        ReadOnlySpan<byte> registers = [high, low, high];
        Span<byte?> values = stackalloc byte?[3];
        try
        {
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                if (controller.ReadBatch(registers, values) == registers.Length && values[0] == values[2])
                    return (values[0] << 8) | values[1];
            }

            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}
