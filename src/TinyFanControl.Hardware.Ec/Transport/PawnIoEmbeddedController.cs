namespace TinyFanControl.Hardware.Ec.Transport;

/// <summary>
/// The embedded controller through the PawnIO driver: a ThinkPad's own ports where it has them, else the standard ones.
/// </summary>
internal static class PawnIoEmbeddedController
{
    /// <summary>How long the controller may take over one byte. It usually takes microseconds.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(50);

    /// <summary>How often the two ways to a ThinkPad's controller are compared: the register may change in between.</summary>
    private const int Comparisons = 3;

    /// <summary>
    /// Gets the controller, or <see langword="null"/> when PawnIO isn't installed, this process may not use it, or no
    /// controller answers. Reads <paramref name="register"/> to tell, which the caller's validated profile names, and
    /// writes nothing.
    /// </summary>
    /// <remarks>
    /// Without the rights, the driver can't be opened and neither set of ports is. With them, the standard module loads on
    /// any machine, so only a read that completes proves that a controller is there.
    /// </remarks>
    public static IEmbeddedController? TryOpen(byte register)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        return Choose(TryOpen(PawnIoEcPorts.TryOpenThinkPad(), register), TryOpen(PawnIoEcPorts.TryOpenStandard(), register), register);
    }

    /// <summary>
    /// Picks a ThinkPad's own ports, unless <paramref name="register"/> reads something else there than through the standard
    /// ones: then they aren't what they are taken for. Closes the one it doesn't pick.
    /// </summary>
    internal static IEmbeddedController? Choose(IEmbeddedController? thinkPad, IEmbeddedController? standard, byte register)
    {
        if (thinkPad is null || standard is null)
            return thinkPad ?? standard;

        for (var comparison = 0; comparison < Comparisons; comparison++)
        {
            if (EcRegisters.TryRead(thinkPad, register) is { } value && EcRegisters.TryRead(standard, register) == value)
            {
                standard.Dispose();
                return thinkPad;
            }
        }

        thinkPad.Dispose();
        return standard;
    }

    private static EcProtocol? TryOpen(IEcPorts? ports, byte register)
    {
        if (ports is null)
            return null;

        var controller = new EcProtocol(ports, EcBusMutex.Create(), Wait);
        try
        {
            controller.Read(register);
            return controller;
        }
        catch (TimeoutException)
        {
            controller.Dispose();
            return null;
        }
    }
}
