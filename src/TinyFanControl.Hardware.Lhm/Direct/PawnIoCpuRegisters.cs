using System.Buffers.Binary;
using System.ComponentModel;
using LibreHardwareMonitor.Hardware;
using TinyFanControl.Hardware.Platform;
using Windows.Win32;
using Windows.Win32.System.SystemInformation;

namespace TinyFanControl.Hardware.Lhm.Direct;

/// <summary>
/// A processor's registers through the PawnIO modules LibreHardwareMonitor embeds, loaded a second time: its own copy
/// can't be reached.
/// </summary>
/// <remarks>
/// Not through its public <c>IntelMsr</c> and <c>AmdFamily17</c>: they allocate on every read, and give 0 for a register
/// the driver refused.
/// </remarks>
internal sealed class PawnIoCpuRegisters : IMsrReader, ISmnReader
{
    private const string IntelModule = "LibreHardwareMonitor.Resources.PawnIo.IntelMSR.bin";
    private const string ZenModule = "LibreHardwareMonitor.Resources.PawnIo.AMDFamily17.bin";

    /// <summary>Other programs hold the port for a few register reads.</summary>
    private static readonly TimeSpan PortWait = TimeSpan.FromMilliseconds(100);

    private readonly PawnIoModule module;
    private readonly SharedBusMutex? port;
    private readonly byte[] call;
    private readonly byte[] result = new byte[sizeof(ulong)];

    private PawnIoCpuRegisters(PawnIoModule module, string function, SharedBusMutex? port)
    {
        this.module = module;
        this.port = port;
        call = PawnIoModule.Call(function, arguments: 1);
    }

    /// <summary>Gets an Intel CPU's registers, or <see langword="null"/> without PawnIO or the right to use it.</summary>
    public static IMsrReader? TryOpenIntel() =>
        TryLoad(IntelModule) is { } module ? new PawnIoCpuRegisters(module, "ioctl_read_msr", port: null) : null;

    /// <summary>Gets a Zen CPU's registers, or <see langword="null"/> without PawnIO or the right to use it.</summary>
    public static ISmnReader? TryOpenZen() =>
        TryLoad(ZenModule) is { } module ? new PawnIoCpuRegisters(module, "ioctl_read_smn", new SharedBusMutex(@"Global\Access_PCI")) : null;

    public unsafe ulong? Read(uint register, GroupAffinity? core)
    {
        if (core is not { } affinity)
            return Read((ulong)register);

        var wanted = new GROUP_AFFINITY { Mask = (nuint)affinity.Mask, Group = affinity.Group };
        GROUP_AFFINITY previous = default;
        if (!PInvoke.SetThreadGroupAffinity(PInvoke.GetCurrentThread(), &wanted, &previous))
            return null;

        try
        {
            return Read((ulong)register);
        }
        finally
        {
            _ = PInvoke.SetThreadGroupAffinity(PInvoke.GetCurrentThread(), &previous, null);
        }
    }

    public uint? Read(uint address) => (uint?)Read((ulong)address);

    public bool TryEnter() => port!.TryEnter(PortWait);

    public void Exit() => port!.Exit();

    public void Dispose()
    {
        module.Dispose();
        port?.Dispose();
    }

    private ulong? Read(ulong register)
    {
        PawnIoModule.SetArgument(call, 0, register);
        try
        {
            return module.Execute(call, result) == result.Length ? BinaryPrimitives.ReadUInt64LittleEndian(result) : null;
        }
        catch (Win32Exception)
        {
            return null; // The module refuses a register the CPU doesn't have.
        }
    }

    private static PawnIoModule? TryLoad(string name)
    {
        using var resource = typeof(Computer).Assembly.GetManifestResourceStream(name);
        return resource is null ? null : PawnIoModule.TryLoad(resource);
    }
}
