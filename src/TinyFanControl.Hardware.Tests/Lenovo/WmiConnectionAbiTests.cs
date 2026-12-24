using TinyFanControl.Hardware.Lenovo;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Lenovo;

/// <summary>
/// Exercises <see cref="WmiConnection"/>, <see cref="WmiObject"/> and <see cref="WmiParameters"/> against Windows' real
/// WMI COM runtime (read-only, no special hardware required).
/// </summary>
public sealed class WmiConnectionAbiTests
{
    private const uint HkeyLocalMachine = 0x80000002;

    [Fact]
    public void TryConnect_EnumeratesBuiltInWin32OperatingSystem()
    {
        using var connection = WmiConnection.TryConnect(@"root\CIMV2");
        Assert.NotNull(connection);

        using var os = connection.TryFindFirst("Win32_OperatingSystem");
        Assert.NotNull(os);

        using var missing = connection.TryFindFirst("TinyFanControl_NonExistent_WmiClass");
        Assert.Null(missing);
    }

    [Fact]
    public void Invoke_ExecutesWin32ProcessGetOwnerSidAndReadsReturnValue()
    {
        using var connection = WmiConnection.TryConnect(@"root\CIMV2");
        Assert.NotNull(connection);

        using var process = new WmiObject(connection, "Win32_Process", $"Win32_Process.Handle=\"{Environment.ProcessId}\"");
        using var output = process.Invoke("GetOwnerSid", input: null);
        Assert.NotNull(output);
        Assert.Equal(0u, output.GetUInt32("ReturnValue"));
    }

    [Fact]
    public void WmiParameters_RoundTripsUInt32AndAcceptsByteArraySafeArrayOnRealWmiSignature()
    {
        using var connection = WmiConnection.TryConnect(@"root\default");
        Assert.NotNull(connection);

        // Exercises GetObject, GetMethod, SpawnInstance, SafeArrayCreateVector, SafeArrayAccessData, Put, Get and VariantClear.
        using var reg = new WmiObject(connection, "StdRegProv", "StdRegProv");
        using var input = reg.CreateMethodParameters("SetBinaryValue");
        input.SetUInt32("hDefKey", HkeyLocalMachine);
        Assert.Equal(HkeyLocalMachine, input.GetUInt32("hDefKey"));

        input.SetByteArray("uValue", [1, 2, 3, 4]);
    }
}
