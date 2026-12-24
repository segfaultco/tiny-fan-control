using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>
/// A ThinkPad's embedded controller as <c>.issue/hw/thinkpad.md</c> describes it: the fan mode in 0x2F, the speed in
/// 0x84–0x85, temperatures from 0x78. Two of its temperature registers read absent.
/// </summary>
internal sealed class FakeEc : IEmbeddedController
{
    public const byte FanControl = 0x2F;
    public const byte FanSpeed = 0x84;

    public static MachineIdentity ThinkPad { get; } = new("LENOVO", "20U9004HIX", "20U9004HIX", "N2WET52W (1.42 )", "ThinkPad X1 Carbon Gen 8");

    public FakeEc()
    {
        Registers[FanControl] = 0x80;
        Registers[0x78] = 48;
        Registers[0x79] = 45;
        Registers[0x7A] = 0x80;
        Registers[0x7C] = 0;
        Registers[0x7D] = 38;
        Registers[0x7E] = 36;
    }

    public byte[] Registers { get; } = new byte[256];

    /// <summary>Gets the temperature registers that read a temperature.</summary>
    public static byte[] PresentTemperatures { get; } = [0x78, 0x79, 0x7D, 0x7E];

    public int Reads { get; private set; }

    public int Writes => Written.Count + LostOrFailed;

    /// <summary>Gets every write the controller kept, in order.</summary>
    public List<(byte Register, byte Value)> Written { get; } = [];

    /// <summary>Gets or sets the number of the write, counted from 1, that fails once as a controller that doesn't answer.</summary>
    public int? FailingWrite { get; set; }

    /// <summary>Gets or sets what happens just before a write reaches the controller.</summary>
    public Action? BeforeWrite { get; set; }

    private int LostOrFailed { get; set; }

    /// <summary>Gets or sets whether the controller stopped answering.</summary>
    public bool IsSilent { get; set; }

    /// <summary>Gets or sets how many of the next writes it takes and forgets.</summary>
    public int WritesToLose { get; set; }

    /// <summary>Gets or sets whether it keeps something else than what is written.</summary>
    public bool GarblesWrites { get; set; }

    public bool IsUnderFirmwareControl => (Registers[FanControl] & 0x80) != 0;

    /// <summary>Gets or sets what the fan turns at while the firmware drives it; 2600 RPM when <see langword="null"/>.</summary>
    public Func<int>? FirmwareRpm { get; set; }

    /// <summary>What the fan turns at in the mode 0x2F holds, as a ThinkPad's might.</summary>
    public int Rpm => Registers[FanControl] switch
    {
        var mode when (mode & 0x80) != 0 => FirmwareRpm?.Invoke() ?? 2600,
        var mode when (mode & 0x40) != 0 => 5800,
        var level => (level & 0x07) * 600,
    };

    /// <summary>Gets or sets a speed that replaces the one the mode gives.</summary>
    public int? FixedRpm { get; set; }

    /// <summary>Gets or sets what happens just before a register is read, e.g. the fan's speed changing.</summary>
    public Action<byte>? BeforeRead { get; set; }

    public int ReadBatch(ReadOnlySpan<byte> registers, Span<byte?> values) => ReadBatch(this, registers, values);

    internal static int ReadBatch(IEmbeddedController controller, ReadOnlySpan<byte> registers, Span<byte?> values)
    {
        var done = 0;
        try
        {
            for (; done < registers.Length; done++)
                values[done] = controller.Read(registers[done]);
        }
        catch (TimeoutException) when (done > 0)
        {
            return done;
        }

        return done;
    }

    public byte Read(byte register)
    {
        if (IsSilent)
            throw new TimeoutException("The fake controller is silent.");

        BeforeRead?.Invoke(register);
        Reads++;
        var rpm = FixedRpm ?? Rpm;
        return register switch
        {
            FanSpeed => (byte)rpm,
            FanSpeed + 1 => (byte)(rpm >> 8),
            _ => Registers[register],
        };
    }

    public byte WriteAndReadBack(byte register, byte value)
    {
        Write(register, value);
        return Read(register);
    }

    private void Write(byte register, byte value)
    {
        BeforeWrite?.Invoke();
        if (IsSilent)
            throw new TimeoutException("The fake controller is silent.");

        if (FailingWrite is { } failing && Writes + 1 == failing)
        {
            FailingWrite = null;
            LostOrFailed++;
            throw new TimeoutException("The fake controller didn't answer.");
        }

        if (WritesToLose > 0)
        {
            WritesToLose--;
            LostOrFailed++;
            return;
        }

        var kept = GarblesWrites ? (byte)(value ^ 0x01) : value;
        Written.Add((register, kept));
        Registers[register] = kept;
    }

    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}
