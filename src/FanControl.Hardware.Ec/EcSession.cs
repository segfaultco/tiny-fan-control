using System.Text;
using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.Hardware.Ec.Profiles;
using FanControl.Hardware.Ec.Transport;
using FanControl.Hardware.Platform;

namespace FanControl.Hardware.Ec;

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
    private readonly EcTestMark testMark;
    private readonly string evidence;
    private readonly EcTemperature[] temperatures;
    private readonly EcControlWriter? writer;

    // What the last update read.
    private float? fanSpeed;
    private readonly float?[] temperatureReadings;

    private bool disposed;

    /// <param name="testMark">Set while a test's hand-back is unconfirmed: until recovery clears it, the fan isn't driven.</param>
    public EcSession(IEmbeddedController controller, EcProfile profile, EcSource source, DrivenMark drivenMark, EcTestMark testMark, string evidence)
    {
        this.controller = controller;
        this.profile = profile;
        this.source = source;
        this.drivenMark = drivenMark;
        this.testMark = testMark;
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

        if (scope.Includes(Fans[0].Id))
            fanSpeed = profile.Fan.TryReadSpeed(controller);

        UpdateTemperatures(scope);
        return ValueTask.CompletedTask;
    }

    public string Describe()
    {
        ThrowIfDisposed();
        var fan = profile.Fan;
        var text = new StringBuilder();
        text.AppendLine($"Profile: {profile.Name}, {source}, {(fan.Control is null ? "monitored only" : "controlled")}");
        if (testMark.IsSet)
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

    /// <summary>Reads the temperatures in scope in one go, which costs less than one by one.</summary>
    private void UpdateTemperatures(ReadScope scope)
    {
        Span<int> indexes = stackalloc int[temperatures.Length];
        Span<byte> registers = stackalloc byte[temperatures.Length];
        Span<byte?> values = stackalloc byte?[temperatures.Length];
        var count = 0;
        for (var index = 0; index < temperatures.Length; index++)
        {
            if (!scope.Includes(TemperatureSensors[index].Id))
                continue;

            indexes[count] = index;
            registers[count++] = temperatures[index].Register;
        }

        EcRegisters.TryRead(controller, registers[..count], values[..count]);
        for (var read = 0; read < count; read++)
            temperatureReadings[indexes[read]] = values[read];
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
        if (testMark.IsSet)
            throw new InvalidOperationException("A fan control test couldn't confirm that the firmware took this fan back. Restart the service to recover it before driving it.");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
