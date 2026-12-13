using LibreHardwareMonitor.PawnIo;

namespace FanControl.Hardware.Ec.Transport;

/// <summary>
/// The embedded controller through the PawnIO driver, with the signed module that LibreHardwareMonitor ships for its ports.
/// </summary>
internal static class PawnIoEmbeddedController
{
    /// <summary>How long the controller may take over one byte. It usually takes microseconds.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(50);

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

        LpcAcpiEc module;
        try
        {
            module = new LpcAcpiEc();
        }
        catch (Exception)
        {
            return null;
        }

        var controller = new EcProtocol(new Ports(module), EcBusMutex.Create(), Wait);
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

    private sealed class Ports(LpcAcpiEc module) : IEcPorts
    {
        private const byte DataPort = 0x62;
        private const byte CommandPort = 0x66;

        public byte ReadStatus() => module.ReadPort(CommandPort);

        public void WriteCommand(byte command) => module.WritePort(CommandPort, command);

        public byte ReadData() => module.ReadPort(DataPort);

        public void WriteData(byte value) => module.WritePort(DataPort, value);

        public void Dispose() => module.Close();
    }
}
