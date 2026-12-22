using System.ComponentModel;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Transport;

/// <summary>The embedded controller's ports through the PawnIO driver.</summary>
/// <remarks>
/// Each set of ports has its own signed PawnIO module, embedded in this assembly, which reaches those ports and no others.
/// Both modules have the same two functions. A call reuses its buffers, as each reading makes many.
/// </remarks>
internal sealed class PawnIoEcPorts : IEcPorts
{
    internal const string StandardModule = "LpcACPIEC.bin";
    internal const string ThinkPadModule = "LpcThinkpadEC.bin";

    private readonly PawnIoModule module;
    private readonly ushort dataPort;
    private readonly ushort commandPort;
    private readonly byte[] readCall = PawnIoModule.Call("ioctl_pio_read", arguments: 1);
    private readonly byte[] readResult = new byte[sizeof(ulong)];
    private readonly byte[] writeCall = PawnIoModule.Call("ioctl_pio_write", arguments: 2);

    private PawnIoEcPorts(PawnIoModule module, ushort dataPort, ushort commandPort, bool areSharedWithWindows)
    {
        this.module = module;
        this.dataPort = dataPort;
        this.commandPort = commandPort;
        AreSharedWithWindows = areSharedWithWindows;
    }

    public bool AreSharedWithWindows { get; }

    /// <summary>
    /// Gets the ports of the ACPI specification, or <see langword="null"/> when PawnIO isn't installed or this process may
    /// not use it. The module loads on any machine: only a register that reads proves that a controller is there.
    /// </summary>
    public static PawnIoEcPorts? TryOpenStandard() =>
        TryOpen(StandardModule, dataPort: 0x62, commandPort: 0x66, areSharedWithWindows: true);

    /// <summary>
    /// Gets a ThinkPad's second way to its controller: the same protocol and registers on ports that Windows' own driver
    /// doesn't use, so no answer is lost to it. Reading them is also faster. Gives <see langword="null"/> where
    /// <see cref="TryOpenStandard"/> does, and where the module refuses to load: on a machine that isn't a ThinkPad, or
    /// whose controller doesn't answer there.
    /// </summary>
    public static PawnIoEcPorts? TryOpenThinkPad() =>
        TryOpen(ThinkPadModule, dataPort: 0x1600, commandPort: 0x1604, areSharedWithWindows: false);

    private static PawnIoEcPorts? TryOpen(string moduleName, ushort dataPort, ushort commandPort, bool areSharedWithWindows)
    {
        using var resource = typeof(PawnIoEcPorts).Assembly.GetManifestResourceStream(moduleName)
            ?? throw new InvalidOperationException($"{moduleName} isn't embedded.");
        return PawnIoModule.TryLoad(resource) is { } module
            ? new PawnIoEcPorts(module, dataPort, commandPort, areSharedWithWindows)
            : null;
    }

    public byte ReadStatus() => Read(commandPort);

    public void WriteCommand(byte command) => Write(commandPort, command);

    public byte ReadData() => Read(dataPort);

    public void WriteData(byte value) => Write(dataPort, value);

    public void Dispose() => module.Dispose();

    private byte Read(ushort port)
    {
        PawnIoModule.SetArgument(readCall, 0, port);
        Execute(readCall, readResult);
        return readResult[0];
    }

    private void Write(ushort port, byte value)
    {
        PawnIoModule.SetArgument(writeCall, 0, port);
        PawnIoModule.SetArgument(writeCall, 1, value);
        Execute(writeCall, []);
    }

    private void Execute(byte[] call, byte[] result)
    {
        try
        {
            module.Execute(call, result);
        }
        catch (Win32Exception exception)
        {
            // To its callers, a controller the driver stopped reaching is one that doesn't answer.
            throw new TimeoutException("The embedded controller can't be reached through PawnIO.", exception);
        }
    }
}
