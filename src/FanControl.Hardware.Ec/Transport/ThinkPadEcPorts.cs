using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;
using FanControl.Hardware.Platform;

namespace FanControl.Hardware.Ec.Transport;

/// <summary>
/// A ThinkPad's second way to its embedded controller: the same protocol and registers on ports 0x1600 and 0x1604, which
/// Windows' own driver doesn't use, so no answer is lost to it. Reading them is also faster than the standard ports.
/// </summary>
/// <remarks>
/// Goes through PawnIO's signed <c>LpcThinkpadEC</c> module, which this assembly embeds and which loads only on a ThinkPad
/// whose controller answers there. A call reuses its buffers, as each reading makes many.
/// </remarks>
internal sealed class ThinkPadEcPorts : IEcPorts
{
    private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";
    private const string ModuleName = "LpcThinkpadEC.bin";

    private const uint LoadCode = 0xA1B22084; // CTL_CODE(0xA1B2, 0x821, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint ExecuteCode = 0xA1B22104; // CTL_CODE(0xA1B2, 0x841, METHOD_BUFFERED, FILE_ANY_ACCESS)

    /// <summary>A call starts with the name of the module's function, then has its arguments, 64 bits each.</summary>
    private const int NameSize = 32;

    private const ushort DataPort = 0x1600;
    private const ushort CommandPort = 0x1604;

    private readonly DeviceDriver driver;
    private readonly byte[] readCall = Call("ioctl_pio_read", arguments: 1);
    private readonly byte[] readResult = new byte[sizeof(ulong)];
    private readonly byte[] writeCall = Call("ioctl_pio_write", arguments: 2);

    private ThinkPadEcPorts(DeviceDriver driver) => this.driver = driver;

    public bool AreSharedWithWindows => false;

    /// <summary>
    /// Gets the ports, or <see langword="null"/> when PawnIO isn't installed, this process may not use it, or the machine
    /// has no such ports.
    /// </summary>
    public static ThinkPadEcPorts? TryOpen()
    {
        if (DeviceDriver.TryOpen(DevicePath) is not { } driver)
            return null;

        try
        {
            driver.Send(LoadCode, Module(), []);
            return new ThinkPadEcPorts(driver);
        }
        catch (Win32Exception)
        {
            driver.Dispose();
            return null;
        }
    }

    public byte ReadStatus() => Read(CommandPort);

    public void WriteCommand(byte command) => Write(CommandPort, command);

    public byte ReadData() => Read(DataPort);

    public void WriteData(byte value) => Write(DataPort, value);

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

    private static byte[] Module()
    {
        using var resource = typeof(ThinkPadEcPorts).Assembly.GetManifestResourceStream(ModuleName)
            ?? throw new InvalidOperationException($"{ModuleName} isn't embedded.");
        var module = new byte[resource.Length];
        resource.ReadExactly(module);
        return module;
    }
}
