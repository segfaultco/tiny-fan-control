using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Lenovo;

/// <summary>A Legion Go's one fan, its CPU temperature and its thermal modes.</summary>
internal sealed class LegionGoSession : IHardwareSession
{
    private const uint FanSpeedFeature = 0x04030001;
    private const uint CpuTemperatureFeature = 0x05040000;

    private const uint QuietMode = 1;
    private const uint BalancedMode = 2;
    private const uint PerformanceMode = 3;
    private const uint CustomMode = 0xFF;

    private const string FanId = $"{LegionGoBackend.BackendId}:fan";
    private const string CpuTemperatureId = $"{LegionGoBackend.BackendId}:temperature/cpu";
    private const string ProfilesId = $"{LegionGoBackend.BackendId}:profiles";
    private const string QuietId = $"{LegionGoBackend.BackendId}:profile/quiet";
    private const string BalancedId = $"{LegionGoBackend.BackendId}:profile/balanced";
    private const string PerformanceId = $"{LegionGoBackend.BackendId}:profile/performance";
    private const string CustomId = $"{LegionGoBackend.BackendId}:profile/custom";

    // No other mode may be written: 0xE0 ("Extreme") is unfinished in the firmware, with power limits of 0 W.
    private static readonly (uint Mode, ThermalProfile Profile)[] Modes =
    [
        (QuietMode, new(QuietId, "Quiet")),
        (BalancedMode, new(BalancedId, "Balanced")),
        (PerformanceMode, new(PerformanceId, "Performance")),
        (CustomMode, new(CustomId, "Custom")),
    ];

    private readonly ILegionGoFirmware firmware;
    private readonly DrivenMark drivenMark;

    // What the last update read.
    private float? fanSpeed;
    private float? cpuTemperature;
    private uint? mode;

    private bool disposed;

    public LegionGoSession(ILegionGoFirmware firmware, LegionGoModel model, DrivenMark drivenMark)
    {
        this.firmware = firmware;
        this.drivenMark = drivenMark;

        FanControllers = model.HasFanTable ? [CreateController()] : [];
        Fans =
        [
            new FanDevice(FanId)
            {
                Name = $"{model.Name} - Fan",
                HardwareName = model.Name,
                HardwareKind = HardwareKind.Motherboard,
                FanController = FanControllers.SingleOrDefault(),
                RefreshHandler = _ => ValueTask.FromResult(fanSpeed),
            },
        ];
        TemperatureSensors =
        [
            new TemperatureSensor(CpuTemperatureId)
            {
                Name = $"{model.Name} - CPU",
                HardwareName = model.Name,
                HardwareKind = HardwareKind.Cpu,
                RefreshHandler = _ => ValueTask.FromResult(cpuTemperature),
            },
        ];

        // Custom may start the table stored in the firmware, so a model that can't hand its fan back goes without it.
        var modes = model.HasFanTable ? Modes : Modes.Where(entry => entry.Mode != CustomMode);
        ThermalProfiles =
        [
            new ThermalProfileControl(ProfilesId, modes.Select(entry => entry.Profile))
            {
                RefreshHandler = _ => ValueTask.FromResult(ProfileIdOf(mode)),
                SelectHandler = (profileId, _) => SelectProfile(profileId),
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

        if (scope.Includes(FanId))
            fanSpeed = firmware.ReadFeature(FanSpeedFeature);

        if (scope.Includes(CpuTemperatureId))
            cpuTemperature = firmware.ReadFeature(CpuTemperatureFeature);

        if (scope.Includes(ProfilesId))
            mode = firmware.ReadMode();

        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        firmware.Dispose();
    }

    /// <remarks>
    /// The firmware takes a table in any mode, so acquiring the fan doesn't switch to Custom: that would also raise the
    /// power limit, from 8 W in Quiet to 30 W.
    /// </remarks>
    private FirmwareCurveController CreateController() => new(FanId, LegionGoFanTable.Shape)
    {
        UploadHandler = (table, _) => Upload(table),
        ReadBackHandler = _ => ReadBack(),
        ReleaseHandler = _ => Release(),
    };

    private Task Upload(FirmwareCurveTable table)
    {
        ThrowIfDisposed();
        drivenMark.Set();
        firmware.WriteFanTable(LegionGoFanTable.Encode(table));
        return Task.CompletedTask;
    }

    private ValueTask<FirmwareCurveTable> ReadBack()
    {
        ThrowIfDisposed();
        return ValueTask.FromResult(new FirmwareCurveTable(firmware.ReadFanTable().Select(speed => (int)speed)));
    }

    /// <summary>
    /// Makes the firmware drop the table, by selecting the mode it is already in. Custom keeps the table, so the fan
    /// leaves Custom and comes back.
    /// </summary>
    private Task Release()
    {
        ThrowIfDisposed();
        if (!drivenMark.IsSet)
            return Task.CompletedTask;

        switch (firmware.ReadMode())
        {
            case CustomMode:
                firmware.SelectMode(PerformanceMode);
                firmware.SelectMode(CustomMode);
                break;

            case { } current and (QuietMode or BalancedMode or PerformanceMode):
                firmware.SelectMode(current);
                break;

            default:
                firmware.SelectMode(BalancedMode);
                break;
        }

        drivenMark.Clear();
        return Task.CompletedTask;
    }

    private Task SelectProfile(string profileId)
    {
        ThrowIfDisposed();
        firmware.SelectMode(Modes.Single(entry => entry.Profile.Id == profileId).Mode);
        return Task.CompletedTask;
    }

    private static string? ProfileIdOf(uint? mode) => mode switch
    {
        QuietMode => QuietId,
        BalancedMode => BalancedId,
        PerformanceMode => PerformanceId,
        CustomMode => CustomId,
        _ => null,
    };

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
}
