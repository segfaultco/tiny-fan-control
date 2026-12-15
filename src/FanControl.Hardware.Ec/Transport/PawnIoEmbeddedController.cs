using LibreHardwareMonitor.PawnIo;

namespace FanControl.Hardware.Ec.Transport;

/// <summary>
/// The embedded controller through the PawnIO driver: a ThinkPad's own ports where it has them (<see cref="ThinkPadEcPorts"/>),
/// else the standard ones, with the signed module that LibreHardwareMonitor ships for them.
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
    /// Without the rights, LibreHardwareMonitor's module loads anyway and reads every port as 0, so only a read that
    /// completes proves that the controller is there.
    /// </remarks>
    public static IEmbeddedController? TryOpen(byte register)
    {
        if (!OperatingSystem.IsWindows() || !PawnIo.IsInstalled)
            return null;

        return Choose(TryOpen(ThinkPadEcPorts.TryOpen(), register), TryOpen(StandardPorts.TryOpen(), register), register);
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

    /// <summary>The ports of the ACPI specification: data at 0x62, status and command at 0x66.</summary>
    private sealed class StandardPorts(LpcAcpiEc module) : IEcPorts
    {
        private const byte DataPort = 0x62;
        private const byte CommandPort = 0x66;

        public bool AreSharedWithWindows => true;

        public static StandardPorts? TryOpen()
        {
            try
            {
                return new StandardPorts(new LpcAcpiEc());
            }
            catch (Exception)
            {
                return null;
            }
        }

        public byte ReadStatus() => module.ReadPort(CommandPort);

        public void WriteCommand(byte command) => module.WritePort(CommandPort, command);

        public byte ReadData() => module.ReadPort(DataPort);

        public void WriteData(byte value) => module.WritePort(DataPort, value);

        public void Dispose() => module.Close();
    }
}
