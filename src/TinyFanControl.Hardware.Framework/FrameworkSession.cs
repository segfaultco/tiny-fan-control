using System.Buffers.Binary;
using System.Text;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Framework;

/// <summary>A Framework laptop's fans and temperatures, through its ChromeOS embedded controller.</summary>
/// <remarks>
/// <para>
/// One read of the memory map gives every fan's speed and every temperature. A duty takes the fan from the controller's
/// own thermal control, and the controller keeps running it until a command of its own hands the fan back. So a
/// <see cref="DrivenMark"/> stays while any fan may be driven: after a crash, the next run hands back every fan once.
/// </para>
/// <para>
/// A fan is driven alone with version 1 of both commands. A controller that only takes version 0 drives and hands
/// back every fan at once, so its fans are driven only when it has one; with more, they are read only.
/// </para>
/// </remarks>
internal sealed class FrameworkSession : IHardwareSession
{
    /// <summary>ec_temp_sensor_type: the CPU, then the board and the case.</summary>
    private const byte CpuSensor = 0;
    private const byte BoardSensor = 1;
    private const byte CaseSensor = 2;

    private readonly ICrosEc controller;
    private readonly int[] fanIndexes;
    private readonly int[] sensorIndexes;
    private readonly bool perFan;
    private readonly byte thermalVersion;
    private readonly string[] sensorNames;
    private readonly DrivenMark drivenMark;

    /// <summary>By the fan's index in the memory map: driven by this run, or maybe by a run that crashed.</summary>
    private readonly bool[] driven = new bool[CrosEcMemoryMap.FanCount];

    // What the last update read, stored in one reused buffer so ticks allocate nothing.
    private readonly byte[] readingsBuffer = new byte[CrosEcMemoryMap.ReadingsSize];

    /// <summary>False until the first update, although opening the session reads the memory map into the same buffer.</summary>
    private bool hasReadings;

    /// <summary>The devices whose readings one read of the memory map gives.</summary>
    private readonly string[] readingIds;

    private bool disposed;

    public FrameworkSession(ICrosEc controller, string model, DrivenMark drivenMark)
    {
        this.controller = controller;
        this.drivenMark = drivenMark;
        controller.ReadMemory(0, readingsBuffer);
        ReadOnlySpan<byte> map = readingsBuffer;
        if (!CrosEcMemoryMap.HasSignature(map[CrosEcMemoryMap.Id..]))
            throw new InvalidOperationException("The embedded controller has no ChromeOS EC memory map.");

        thermalVersion = map[CrosEcMemoryMap.ThermalVersion];
        fanIndexes = CrosEcMemoryMap.PresentFans(map);
        sensorIndexes = CrosEcMemoryMap.PresentTemperatures(map);

        perFan = (CrosEcCommands.VersionsOf(controller, CrosEcCommands.SetFanDuty) & 0b10) != 0 &&
                 (CrosEcCommands.VersionsOf(controller, CrosEcCommands.AutomaticFanControl) & 0b10) != 0;
        var drivable = perFan || fanIndexes.Length == 1;
        foreach (var index in fanIndexes)
            driven[index] = drivable && drivenMark.IsSet;

        Fans = fanIndexes.Select(index => CreateFan(model, index, drivable)).ToArray();
        FanControllers = Fans.Select(fan => fan.FanController).OfType<FanController>().ToArray();

        var sensors = sensorIndexes.Select(index => CrosEcCommands.SensorInfo(controller, index) ?? ($"Sensor {index}", byte.MaxValue)).ToArray();
        sensorNames = sensors.Select(sensor => sensor.Name).ToArray();
        TemperatureSensors = sensorIndexes.Select((index, at) => CreateSensor(model, index, sensors[at].Name, sensors[at].Type)).ToArray();
        readingIds = [.. Fans.Select(fan => fan.Id), .. TemperatureSensors.Select(sensor => sensor.Id)];
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles => [];

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        if (Includes(scope, readingIds))
        {
            // A read that fails leaves no reading behind.
            hasReadings = false;
            controller.ReadMemory(0, readingsBuffer);
            hasReadings = true;
        }

        return ValueTask.CompletedTask;
    }

    private static bool Includes(ReadScope scope, string[] ids)
    {
        foreach (var id in ids)
        {
            if (scope.Includes(id))
                return true;
        }

        return false;
    }

    public string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine($"ChromeOS EC memory map, thermal version {thermalVersion}.");
        text.AppendLine($"Fans at indexes {string.Join(", ", fanIndexes)}; " +
            (perFan ? "each driven alone (commands v1)." : fanIndexes.Length == 1 ? "driven with the all-fans commands (v0)." : "read only: the controller drives them only all at once."));
        text.AppendLine($"Temperatures: {string.Join(", ", sensorIndexes.Select((index, at) => $"{index} {sensorNames[at]}"))}.");
        return text.ToString();
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        controller.Dispose();
    }

    private FanDevice CreateFan(string model, int index, bool drivable)
    {
        var id = $"{FrameworkBackend.BackendId}:fan/{index}";
        var name = fanIndexes.Length == 1 ? "Fan" : $"Fan {index + 1}";
        return new FanDevice(id)
        {
            Name = $"{model} - {name}",
            HardwareName = model,
            HardwareKind = HardwareKind.Motherboard,
            FanController = drivable
                ? new DutyController(id, stepPercent: 1f)
                {
                    SetDutyHandler = (percent, _) => SetDuty(index, percent),
                    ReleaseHandler = _ => Release(index),
                }
                : null,
            RefreshHandler = _ => ValueTask.FromResult(hasReadings ? CrosEcMemoryMap.FanSpeed(readingsBuffer, index) : null),
        };
    }

    private TemperatureSensor CreateSensor(string model, int index, string name, byte type) =>
        new($"{FrameworkBackend.BackendId}:temperature/{index}")
        {
            Name = $"{model} - {name}",
            HardwareName = model,
            HardwareKind = type switch
            {
                CpuSensor => HardwareKind.Cpu,
                BoardSensor or CaseSensor => HardwareKind.Motherboard,
                _ => HardwareKind.Other,
            },
            RefreshHandler = _ => ValueTask.FromResult(hasReadings ? CrosEcMemoryMap.Temperature(readingsBuffer, index) : null),
        };

    private Task SetDuty(int fan, float percent)
    {
        ThrowIfDisposed();
        drivenMark.Set();
        driven[fan] = true;
        var duty = (uint)(int)MathF.Round(percent);
        if (perFan)
        {
            // The duty and the fan's index, 32 bits each, as framework_tool sends them. The header declares the index a
            // byte; the controller reads it first, so the rest is padding.
            Span<byte> payload = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(payload, duty);
            BinaryPrimitives.WriteUInt32LittleEndian(payload[4..], (uint)fan);
            Send(CrosEcCommands.SetFanDuty, payload, "the fan's duty");
        }
        else
        {
            Span<byte> payload = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(payload, duty);
            Send(CrosEcCommands.SetFanDuty, payload, "the fan's duty");
        }

        return Task.CompletedTask;
    }

    private Task Release(int fan)
    {
        ThrowIfDisposed();
        if (driven[fan])
        {
            ReadOnlySpan<byte> index = [(byte)fan];
            Send(CrosEcCommands.AutomaticFanControl, perFan ? index : [], "handing the fan back");
        }

        driven[fan] = false;
        if (!driven.Contains(true))
            drivenMark.Clear();

        return Task.CompletedTask;
    }

    private void Send(ushort command, ReadOnlySpan<byte> request, string what)
    {
        var version = (byte)(perFan ? 1 : 0);
        if (controller.Run(command, version, request) is null)
            throw new InvalidOperationException($"The embedded controller refused {what} (command 0x{command:X4} v{version}).");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
