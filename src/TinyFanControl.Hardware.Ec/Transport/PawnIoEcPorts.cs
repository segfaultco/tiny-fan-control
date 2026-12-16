using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;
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

    private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";

    private const uint LoadCode = 0xA1B22084; // CTL_CODE(0xA1B2, 0x821, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint ExecuteCode = 0xA1B22104; // CTL_CODE(0xA1B2, 0x841, METHOD_BUFFERED, FILE_ANY_ACCESS)

    /// <summary>A call starts with the name of the module's function, then has its arguments, 64 bits each.</summary>
    private const int NameSize = 32;

    private readonly DeviceDriver driver;
    private readonly ushort dataPort;
    private readonly ushort commandPort;
    private readonly byte[] readCall = Call("ioctl_pio_read", arguments: 1);
    private readonly byte[] readResult = new byte[sizeof(ulong)];
    private readonly byte[] writeCall = Call("ioctl_pio_write", arguments: 2);

    private PawnIoEcPorts(DeviceDriver driver, ushort dataPort, ushort commandPort, bool areSharedWithWindows)
    {
        this.driver = driver;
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
        if (DeviceDriver.TryOpen(DevicePath) is not { } driver)
            return null;

        try
        {
            driver.Send(LoadCode, Module(moduleName), []);
            return new PawnIoEcPorts(driver, dataPort, commandPort, areSharedWithWindows);
        }
        catch (Win32Exception)
        {
            driver.Dispose();
            return null;
        }
    }

    public byte ReadStatus() => Read(commandPort);

    public void WriteCommand(byte command) => Write(commandPort, command);

    public byte ReadData() => Read(dataPort);

    public void WriteData(byte value) => Write(dataPort, value);

    public void Dispose() => driver.Dispose();

    private byte Read(ushort port)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(readCall.AsSpan(NameSize), port);
        Execute(readCall, readResult);
        return readResult[0];
    }

    private void Write(ushort port, byte value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(writeCall.AsSpan(NameSize), port);
        BinaryPrimitives.WriteUInt64LittleEndian(writeCall.AsSpan(NameSize + sizeof(ulong)), value);
        Execute(writeCall, []);
    }

    private void Execute(byte[] call, byte[] result)
    {
        try
        {
            driver.Send(ExecuteCode, call, result);
        }
        catch (Win32Exception exception)
        {
            // To its callers, a controller the driver stopped reaching is one that doesn't answer.
            throw new TimeoutException("The embedded controller can't be reached through PawnIO.", exception);
        }
    }

    private static byte[] Call(string function, int arguments)
    {
        var call = new byte[NameSize + arguments * sizeof(ulong)];
        Encoding.ASCII.GetBytes(function, call);
        return call;
    }

    private static byte[] Module(string name)
    {
        using var resource = typeof(PawnIoEcPorts).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} isn't embedded.");
        var module = new byte[resource.Length];
        resource.ReadExactly(module);
        return module;
    }
}
