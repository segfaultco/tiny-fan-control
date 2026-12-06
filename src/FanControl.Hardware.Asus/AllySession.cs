using System.Buffers.Binary;
using FanControl.Core.Hardware;
using FanControl.Core.Models;
using FanControl.Hardware.Platform;

namespace FanControl.Hardware.Asus;

/// <summary>A ROG Ally's two fans, its CPU temperature and its thermal modes.</summary>
internal sealed class AllySession : IHardwareSession
{
    private const uint CpuTemperatureDevice = 0x00120094;
    private const uint ModeDevice = 0x00120075;

    private const uint PerformanceMode = 0;
    private const uint TurboMode = 1;
    private const uint SilentMode = 2;

    /// <summary>Speeds read in hundreds of RPM. A busy firmware gives a nonsense reading, well above this.</summary>
    private const int MaxSpeedReading = 120;

    private const string CpuTemperatureId = $"{AllyBackend.BackendId}:temperature/cpu";

    /// <summary>How long the firmware takes to settle in a mode; curves sent sooner may be lost.</summary>
    private static readonly TimeSpan ModeSettleTime = TimeSpan.FromMilliseconds(100);

    private static readonly (string LocalId, string Name, uint SpeedDevice, uint CurveDevice)[] FanMap =
    [
        ("fan/cpu", "CPU fan", 0x00110013, 0x00110024),
        ("fan/gpu", "GPU fan", 0x00110014, 0x00110025),
    ];

    // No other mode may be written: the firmware would reset the fans, then go on with an unset value.
    private static readonly (uint Mode, ThermalProfile Profile)[] Modes =
    [
        (SilentMode, new($"{AllyBackend.BackendId}:profile/silent", "Silent")),
        (PerformanceMode, new($"{AllyBackend.BackendId}:profile/performance", "Performance")),
        (TurboMode, new($"{AllyBackend.BackendId}:profile/turbo", "Turbo")),
    ];

    private readonly IAllyFirmware firmware;
    private readonly DrivenMark drivenMark;

    // What the last update read; speeds in the order of FanMap.
    private readonly float?[] fanSpeeds = new float?[FanMap.Length];
    private float? cpuTemperature;

    /// <summary>The mode last selected here, or the default one. The firmware can't tell which it is in.</summary>
    private uint mode = PerformanceMode;

    private bool disposed;

    public AllySession(IAllyFirmware firmware, string model, DrivenMark drivenMark)
    {
        this.firmware = firmware;
        this.drivenMark = drivenMark;

        Fans = FanMap.Select((fan, index) => new FanDevice($"{AllyBackend.BackendId}:{fan.LocalId}")
        {
            Name = $"{model} - {fan.Name}",
            HardwareName = model,
            HardwareKind = HardwareKind.Motherboard,
            FanController = new FirmwareCurveController($"{AllyBackend.BackendId}:{fan.LocalId}", AllyFanCurve.Shape)
            {
                Name = $"{model} - {fan.Name}",
                UploadHandler = (table, _) => Upload(fan.CurveDevice, table),
                ReleaseHandler = ReleaseAsync,
            },
            RefreshHandler = _ => ValueTask.FromResult(fanSpeeds[index]),
        }).ToArray();
        FanControllers = Fans.Select(fan => fan.FanController).OfType<FanController>().ToArray();
        TemperatureSensors =
        [
            new TemperatureSensor(CpuTemperatureId)
            {
                Name = $"{model} - CPU",
                HardwareName = model,
                HardwareKind = HardwareKind.Cpu,
                RefreshHandler = _ => ValueTask.FromResult(cpuTemperature),
            },
        ];
        ThermalProfiles =
        [
            new ThermalProfileControl($"{AllyBackend.BackendId}:profiles", Modes.Select(entry => entry.Profile))
            {
                Name = model,
                SelectHandler = SelectProfileAsync,
            },
        ];
    }

    public IReadOnlyList<FanDevice> Fans { get; }

    public IReadOnlyList<FanController> FanControllers { get; }

    public IReadOnlyList<TemperatureSensor> TemperatureSensors { get; }

    public IReadOnlyList<ThermalProfileControl> ThermalProfiles { get; }

    public ValueTask UpdateAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        for (var index = 0; index < FanMap.Length; index++)
        {
            if (scope.Includes(Fans[index].Id))
                fanSpeeds[index] = firmware.Read(FanMap[index].SpeedDevice) is <= MaxSpeedReading and var speed ? speed * 100 : null;
        }

        // The firmware says 0 when it has no temperature.
        if (scope.Includes(CpuTemperatureId))
            cpuTemperature = firmware.Read(CpuTemperatureDevice) is > 0 and var temperature ? temperature : null;

        return ValueTask.CompletedTask;
    }

    public async ValueTask ReleaseAllAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var controller in FanControllers)
        {
            await controller.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        firmware.Dispose();
    }

    private Task Upload(uint curveDevice, FirmwareCurveTable table)
    {
        ThrowIfDisposed();
        drivenMark.Set();
        firmware.Write(curveDevice, AllyFanCurve.Encode(table));
        return Task.CompletedTask;
    }

    /// <summary>Makes the firmware drop the curves, by selecting a mode, even the one it is in.</summary>
    /// <remarks>
    /// That drops both fans' curves. A fan that should keep its own runs on the firmware's until its strategy uploads
    /// it again.
    /// </remarks>
    private async Task ReleaseAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        if (!drivenMark.IsSet)
            return;

        await SelectModeAsync(mode, cancellationToken).ConfigureAwait(false);
        drivenMark.Clear();
    }

    private Task SelectProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        return SelectModeAsync(Modes.Single(entry => entry.Profile.Id == profileId).Mode, cancellationToken);
    }

    private async Task SelectModeAsync(uint newMode, CancellationToken cancellationToken)
    {
        var payload = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, newMode);
        firmware.Write(ModeDevice, payload);
        mode = newMode;
        await Task.Delay(ModeSettleTime, cancellationToken).ConfigureAwait(false);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
