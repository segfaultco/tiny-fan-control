using System.Text;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec;

/// <summary>A fan and temperatures in the embedded controller, where <see cref="EcProfile"/> says.</summary>
/// <remarks>
/// <para>
/// The controller keeps a level until something writes another, also after this process dies. So taking the fan sets
/// the driven mark, and releasing it hands the fan back when the mark is set, whoever drove it.
/// </para>
/// <para>
/// Every write goes through <see cref="WriteControl"/>: only to the profile's control register, only a value the profile
/// names, and read back. A profile without a control gives a fan that is only monitored, and nothing is ever written.
/// </para>
/// </remarks>
internal sealed class EcSession : IHardwareSession
{
    private readonly IEmbeddedController controller;
    private readonly EcProfile profile;
    private readonly EcSource source;
    private readonly DrivenMark drivenMark;
    private readonly IEcStore store;
    private readonly string evidence;
    private readonly EcTemperature[] temperatures;
    private readonly EcControlWriter? writer;

    // What the last update read.
    private float? fanSpeed;
    private readonly float?[] temperatureReadings;

    private bool disposed;

    /// <param name="store">Holds the test mark while a test's hand-back is unconfirmed: until recovery clears it, the fan isn't driven.</param>
    public EcSession(IEmbeddedController controller, EcProfile profile, EcSource source, DrivenMark drivenMark, IEcStore store, string evidence)
    {
        this.controller = controller;
        this.profile = profile;
        this.source = source;
        this.drivenMark = drivenMark;
        this.store = store;
        this.evidence = evidence;

        // A register this machine leaves empty would only ever read 0 or 0x80.
        temperatures = profile.Temperatures.Where(temperature => IsTemperature(TryRead(temperature.Register))).ToArray();
        temperatureReadings = new float?[temperatures.Length];

        var fanId = $"{EcBackend.BackendId}:fan/0";
        LevelController? levelController = null;
        if (profile.Fan.Control is { } control)
        {
            writer = new EcControlWriter(controller, control);
            levelController = new LevelController(fanId, control.Levels.Select(level => new FanLevel(level.Label, level.Percent)))
            {
                AcquireHandler = _ => Acquire(),
                SetLevelHandler = (level, _) => SetLevel(level),
                ReleaseHandler = _ => Release(),
            };
        }

        Fans =
        [
            new FanDevice(fanId)
            {
                Name = $"{profile.Name} - Fan",
                HardwareName = profile.Name,
                HardwareKind = HardwareKind.Motherboard,
                FanController = levelController,
                RefreshHandler = _ => ValueTask.FromResult(fanSpeed),
            },
        ];
        FanControllers = levelController is null ? [] : [levelController];
        TemperatureSensors = temperatures.Select(CreateSensor).ToArray();
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; } = [];

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var readFan = scope.Includes(Fans[0].Id);
        UpdateBatch(scope, readFan);
        return ValueTask.CompletedTask;
    }

    public string Describe()
    {
        ThrowIfDisposed();
        var fan = profile.Fan;
        var text = new StringBuilder();
        text.AppendLine($"Profile: {profile.Name}, {source}, {(fan.Control is null ? "monitored only" : "controlled")}");
        if (store.HasTestMark)
            text.AppendLine("A fan control test's hand-back is unconfirmed: the fan isn't driven until the service recovers it at start.");
        text.AppendLine($"Found by: {evidence}");
        var control = fan.Control is { } present
            ? $"control 0x{present.Register:X2} = {Raw(present.Register)} (auto 0x{present.AutoValue:X2})"
            : "monitored only";
        text.AppendLine($"Fan: {control}, " +
            $"speed 0x{fan.RpmRegister:X2} = {Raw(fan.RpmRegister)}{(fan.RpmWidth == 16 ? $" {Raw((byte)(fan.RpmRegister + 1))}" : "")}");
        foreach (var temperature in profile.Temperatures)
        {
            var used = temperatures.Contains(temperature) ? "" : ", left out";
            text.AppendLine($"{temperature.Name}: 0x{temperature.Register:X2} = {Raw(temperature.Register)}{used}");
        }

        return text.ToString();
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        controller.Dispose();
    }

    /// <summary>The only way anything is written: a value the profile names, to its control register, then read back.</summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the profile has no control or doesn't name the value, or when the controller doesn't keep it after a
    /// second write.
    /// </exception>
    internal void WriteControl(byte value)
    {
        ThrowIfDisposed();
        if (writer is null)
            throw new InvalidOperationException("The profile only monitors the fan: nothing may be written.");

        writer.Write(value);
    }

    private TemperatureSensor CreateSensor(EcTemperature temperature, int index) =>
        new($"{EcBackend.BackendId}:temperature/{temperature.Register:X2}")
        {
            Name = $"{profile.Name} - EC {temperature.Name}",
            HardwareName = profile.Name,
            HardwareKind = HardwareKind.Motherboard,
            RefreshHandler = _ => ValueTask.FromResult(temperatureReadings[index]),
        };

    /// <summary>
    /// Reads the fan speed (when in scope) and in-scope temperatures in one EC bus transaction to halve mutex locks
    /// and idle waits. For 16-bit RPM, the [high, low, high] triplet sits first so tear-free consistency is verified
    /// within the same uninterrupted batch.
    /// </summary>
    private void UpdateBatch(ReadScope scope, bool readFan)
    {
        var fanSlots = !readFan ? 0 : profile.Fan.RpmWidth == 16 ? 3 : 1;
        Span<int> tempIndexes = stackalloc int[temperatures.Length];
        Span<byte> registers = stackalloc byte[fanSlots + temperatures.Length];
        Span<byte?> values = stackalloc byte?[fanSlots + temperatures.Length];

        if (readFan)
        {
            var rpmReg = profile.Fan.RpmRegister;
            if (fanSlots == 3)
            {
                var next = (byte)(rpmReg + 1);
                var (high, low) = profile.Fan.RpmBigEndian ? (rpmReg, next) : (next, rpmReg);
                registers[0] = high;
                registers[1] = low;
                registers[2] = high;
            }
            else
            {
                registers[0] = rpmReg;
            }
        }

        var tempCount = 0;
        for (var index = 0; index < temperatures.Length; index++)
        {
            if (!scope.Includes(TemperatureSensors[index].Id))
                continue;

            tempIndexes[tempCount] = index;
            registers[fanSlots + tempCount] = temperatures[index].Register;
            tempCount++;
        }

        var total = fanSlots + tempCount;
        if (total == 0)
            return;

        if (!readFan)
        {
            EcRegisters.TryRead(controller, registers[..tempCount], values[..tempCount]);
            for (var read = 0; read < tempCount; read++)
                temperatureReadings[tempIndexes[read]] = values[read];
            return;
        }

        var firstDone = 0;
        try
        {
            firstDone = controller.ReadBatch(registers[..total], values[..total]);
        }
        catch (TimeoutException)
        {
            firstDone = 0;
        }

        if (fanSlots == 3)
        {
            if (firstDone >= 3 && values[0] is { } high && values[1] is { } low && values[2] == high)
            {
                fanSpeed = (high << 8) | low;
            }
            else
            {
                // Torn read or interrupted before the 3-byte RPM triplet finished; retry RPM safely on its own.
                fanSpeed = profile.Fan.TryReadSpeed(controller);
            }
        }
        else
        {
            fanSpeed = firstDone >= 1 ? values[0] : null;
        }

        var tempDone = Math.Max(0, firstDone - fanSlots);
        if (tempDone < tempCount)
        {
            var remainingStart = fanSlots + tempDone;
            EcRegisters.TryRead(controller, registers[remainingStart..total], values[remainingStart..total]);
        }

        for (var read = 0; read < tempCount; read++)
            temperatureReadings[tempIndexes[read]] = values[fanSlots + read];
    }

    /// <summary>Takes the fan at its fastest level, until a curve writes one.</summary>
    private Task Acquire()
    {
        ThrowIfDisposed();
        ThrowIfRecoveryPending();
        drivenMark.Set();
        WriteControl(writer!.Control.Levels[^1].Value);
        return Task.CompletedTask;
    }

    private Task SetLevel(int level)
    {
        ThrowIfRecoveryPending();
        WriteControl(writer!.Control.Levels[level].Value);
        return Task.CompletedTask;
    }

    private Task Release()
    {
        ThrowIfDisposed();
        if (!drivenMark.IsSet)
            return Task.CompletedTask;

        WriteControl(writer!.Control.AutoValue);
        drivenMark.Clear();
        return Task.CompletedTask;
    }

    /// <summary>Reads a register, or gives <see langword="null"/> when the controller doesn't answer.</summary>
    private byte? TryRead(byte register) => EcRegisters.TryRead(controller, register);

    private string Raw(byte register) => TryRead(register) is { } value ? $"0x{value:X2}" : "no answer";

    /// <summary>A register this machine leaves empty reads 0 or 0x80; the sensor drops any other implausible reading.</summary>
    private static bool IsTemperature(byte? value) => value is > 0 and <= (byte)TemperatureSensor.MaxTemperature;

    /// <summary>
    /// A test that couldn't confirm the hand-back left its mark: curves and Identify stay off this fan until the next start
    /// hands it back. Releasing it stays allowed: that only asks the firmware to take over.
    /// </summary>
    private void ThrowIfRecoveryPending()
    {
        if (store.HasTestMark)
            throw new InvalidOperationException("A fan control test couldn't confirm that the firmware took this fan back. Restart the service to recover it before driving it.");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
