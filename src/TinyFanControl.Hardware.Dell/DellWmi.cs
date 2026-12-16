using System.Buffers.Binary;
using System.ComponentModel;

namespace TinyFanControl.Hardware.Dell;

/// <summary>A Dell laptop's firmware through WMI, which needs no driver.</summary>
internal sealed class DellWmi : IDellFirmware
{
    private const string FanInstance = @"ACPI\PNP0C14\WMDG_0";
    private const string ListInstance = @"ACPI\PNP0C14\ADDV_0";
    private const string ThermalInstance = @"ACPI\PNP0C14\0_0";

    private const uint RunMethod = 1;
    private const int ListSize = 512;

    private static readonly Guid FanInterface = new("F1DDEE52-063C-4784-A11E-8A06684B9B01");
    private static readonly Guid ListInterface = new("8A42EA14-4F2A-FD45-6422-0087F7A7E608");
    private static readonly Guid ThermalInterface = new("A80593CE-A997-11DA-B012-B622A1EF5492");

    private readonly WmiInterface fans;
    private readonly WmiInterface lists;
    private readonly WmiInterface thermal;

    private DellWmi(WmiInterface fans, WmiInterface lists, WmiInterface thermal)
    {
        this.fans = fans;
        this.lists = lists;
        this.thermal = thermal;
    }

    /// <summary>Gets the firmware, or <see langword="null"/> when this machine lacks it or this process isn't elevated.</summary>
    public static DellWmi? TryOpen()
    {
        var fans = WmiInterface.TryOpen(FanInterface);
        var lists = WmiInterface.TryOpen(ListInterface);
        var thermal = WmiInterface.TryOpen(ThermalInterface);
        if (fans is not null && lists is not null && thermal is not null)
            return new DellWmi(fans, lists, thermal);

        fans?.Dispose();
        lists?.Dispose();
        thermal?.Dispose();
        return null;
    }

    public byte[] ReadList(uint method) => lists.Execute(ListInstance, method, stackalloc byte[sizeof(uint)], ListSize);

    public uint? Run(uint command, uint argument)
    {
        Span<byte> request = stackalloc byte[32];
        Span<byte> response = stackalloc byte[32];
        WriteRequest(request, command, argument);
        return TryExecute(fans, FanInstance, request, response) ? Decode(command, response) : null;
    }

    public ThermalModes? RunThermal(uint operation, uint argument)
    {
        Span<byte> request = stackalloc byte[44];
        Span<byte> response = stackalloc byte[44];
        WriteThermalRequest(request, operation, argument);
        return TryExecute(thermal, ThermalInstance, request, response) ? DecodeThermal(response) : null;
    }

    public void Dispose()
    {
        fans.Dispose();
        lists.Dispose();
        thermal.Dispose();
    }

    /// <summary>Lays a command out as four processor registers, each after its size: EAX the command, EBX its argument.</summary>
    internal static byte[] Request(uint command, uint argument)
    {
        var request = new byte[32];
        WriteRequest(request, command, argument);
        return request;
    }

    private static void WriteRequest(Span<byte> request, uint command, uint argument)
    {
        for (var register = 0; register < 4; register++)
            BinaryPrimitives.WriteUInt32LittleEndian(request[(register * 8)..], sizeof(uint));

        BinaryPrimitives.WriteUInt32LittleEndian(request[4..], command);
        BinaryPrimitives.WriteUInt32LittleEndian(request[12..], argument);
    }

    /// <summary>Gets a command's result, or <see langword="null"/> when the firmware refused it or left it as it was.</summary>
    internal static uint? Decode(uint command, ReadOnlySpan<byte> response)
    {
        var result = BinaryPrimitives.ReadUInt32LittleEndian(response[4..]);
        return (result & 0xFFFF) == 0xFFFF || result == command ? null : result;
    }

    /// <summary>Lays a thermal call out: its class and number, four inputs, then room for four results.</summary>
    internal static byte[] ThermalRequest(uint operation, uint argument)
    {
        var request = new byte[44];
        WriteThermalRequest(request, operation, argument);
        return request;
    }

    private static void WriteThermalRequest(Span<byte> request, uint operation, uint argument)
    {
        const ushort thermalClass = 17;
        const ushort thermalCall = 19;

        BinaryPrimitives.WriteUInt16LittleEndian(request, thermalClass);
        BinaryPrimitives.WriteUInt16LittleEndian(request[2..], thermalCall);
        BinaryPrimitives.WriteUInt32LittleEndian(request[4..], operation);
        BinaryPrimitives.WriteUInt32LittleEndian(request[8..], argument);
    }

    /// <summary>Gets a thermal call's results, or <see langword="null"/> when its status isn't success.</summary>
    internal static ThermalModes? DecodeThermal(ReadOnlySpan<byte> response)
    {
        var results = response[20..];
        if (BinaryPrimitives.ReadUInt32LittleEndian(results) != 0)
            return null;

        return new ThermalModes(
            BinaryPrimitives.ReadUInt32LittleEndian(results[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(results[8..]),
            (BinaryPrimitives.ReadUInt32LittleEndian(results[12..]) >> 16) & 0xF);
    }

    /// <summary>Runs a call whose response is as long as its request, or returns false when Windows can't.</summary>
    private static bool TryExecute(WmiInterface target, string instance, ReadOnlySpan<byte> request, Span<byte> response)
    {
        try
        {
            target.Execute(instance, RunMethod, request, response);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
