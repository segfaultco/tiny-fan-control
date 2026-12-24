namespace TinyFanControl.Hardware.Ec.Transport;

/// <summary>Reads the embedded controller's registers the way every reader here does: a register that doesn't answer is
/// missing, never 0.</summary>
internal static class EcRegisters
{
    /// <summary>How many reads a 16-bit value takes: its high byte, its low byte and its high byte again.</summary>
    public const int WordReads = 3;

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
    /// Reads a 16-bit value, or gives <see langword="null"/> when the controller doesn't answer. The high byte may have
    /// changed and come back since the previous sample, so every attempt reads all three bytes afresh.
    /// </summary>
    public static int? TryReadWord(IEmbeddedController controller, byte register, bool bigEndian)
    {
        const int attempts = 3;
        Span<byte> registers = stackalloc byte[WordReads];
        Span<byte?> values = stackalloc byte?[WordReads];
        AskForWord(register, bigEndian, registers);
        try
        {
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                var done = controller.ReadBatch(registers, values);
                if (WordOf(values[..done]) is { } word)
                    return word;
            }

            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a 16-bit value and then independent registers, in one transaction when nothing interrupts. When the value
    /// was cut short or changed meanwhile, only it is read again, before what is still missing of the rest.
    /// </summary>
    /// <param name="registers">Room for the value's <see cref="WordReads"/> reads, then the independent registers.</param>
    /// <param name="values">As much room, then what the independent registers gave.</param>
    public static int? TryReadWordAndOthers(
        IEmbeddedController controller, byte register, bool bigEndian, Span<byte> registers, Span<byte?> values)
    {
        AskForWord(register, bigEndian, registers);
        var done = 0;
        try
        {
            done = controller.ReadBatch(registers, values);
        }
        catch (TimeoutException)
        {
        }

        var word = WordOf(values[..done]) ?? TryReadWord(controller, register, bigEndian);
        done = Math.Max(done, WordReads);
        if (done < registers.Length)
            TryRead(controller, registers[done..], values[done..]);

        return word;
    }

    private static void AskForWord(byte register, bool bigEndian, Span<byte> registers)
    {
        var next = (byte)(register + 1);
        var (high, low) = bigEndian ? (register, next) : (next, register);
        (registers[0], registers[1], registers[2]) = (high, low, high);
    }

    /// <summary>
    /// Gets the 16-bit value a transaction read first, or <see langword="null"/> when it was cut short or the value
    /// changed meanwhile: the low byte counts only between two matching high bytes.
    /// </summary>
    private static int? WordOf(ReadOnlySpan<byte?> values) =>
        values is [{ } high, { } low, { } again, ..] && again == high ? (high << 8) | low : null;
}
