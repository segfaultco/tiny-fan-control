using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;

namespace TinyFanControl.Hardware.Platform;

/// <summary>A signed module loaded into the PawnIO driver, which reaches what the module allows and nothing else.</summary>
public sealed class PawnIoModule : IDisposable
{
    private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";

    private const uint LoadCode = 0xA1B22084; // CTL_CODE(0xA1B2, 0x821, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private const uint ExecuteCode = 0xA1B22104; // CTL_CODE(0xA1B2, 0x841, METHOD_BUFFERED, FILE_ANY_ACCESS)

    /// <summary>A call starts with the name of the module's function, then has its arguments, 64 bits each.</summary>
    private const int NameSize = 32;

    private readonly DeviceDriver driver;

    private PawnIoModule(DeviceDriver driver) => this.driver = driver;

    /// <summary>
    /// Loads <paramref name="module"/>, or gives <see langword="null"/> when PawnIO isn't installed, this process may not
    /// use it, or the module refuses this machine.
    /// </summary>
    /// <param name="module">The module's file, or the resource that embeds it.</param>
    public static PawnIoModule? TryLoad(Stream module)
    {
        if (DeviceDriver.TryOpen(DevicePath) is not { } driver)
            return null;

        try
        {
            var content = new byte[module.Length];
            module.ReadExactly(content);
            driver.Send(LoadCode, content, []);
            return new PawnIoModule(driver);
        }
        catch (Win32Exception)
        {
            driver.Dispose();
            return null;
        }
    }

    /// <summary>Lays out a call of <paramref name="function"/>, to use again for each call: only its arguments change.</summary>
    public static byte[] Call(string function, int arguments)
    {
        var call = new byte[NameSize + arguments * sizeof(ulong)];
        Encoding.ASCII.GetBytes(function, call);
        return call;
    }

    /// <summary>Sets an argument of a <see cref="Call"/>.</summary>
    public static void SetArgument(byte[] call, int index, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(call.AsSpan(NameSize + index * sizeof(ulong)), value);

    /// <returns>How many bytes of <paramref name="result"/> the module filled.</returns>
    /// <exception cref="Win32Exception">Thrown when the module refuses the call.</exception>
    public int Execute(ReadOnlySpan<byte> call, Span<byte> result) => driver.Send(ExecuteCode, call, result);

    public void Dispose() => driver.Dispose();
}
