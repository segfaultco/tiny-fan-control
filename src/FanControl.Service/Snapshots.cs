using FanControl.App;
using FanControl.Core.Models;
using FanControl.Ipc;

namespace FanControl.Service;

/// <summary>What the service tells its clients about the app, as one snapshot.</summary>
public static class Snapshots
{
    /// <param name="update">What the updater tells, if there is one.</param>
    public static CurrentSnapshotMessage Of(IFanControlApp app, UpdateStatusDto? update = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        var backends = app.Backends
            .Select(backend => new CurrentSnapshotMessage.BackendDto(backend.Id, (ProbeResultDto)backend.Probe.Result, backend.Probe.Reason))
            .ToArray();

        var sensors = app.TemperatureSensors
            .Select(sensor => new CurrentSnapshotMessage.TemperatureSensorDto(
                sensor.Id,
                sensor.Name,
                sensor.HardwareName,
                (HardwareKindDto)sensor.HardwareKind,
                sensor.CurrentTemperature))
            .ToArray();

        var fanCurves = app.FanCurves
            .Select(curve => new CurrentSnapshotMessage.FanCurveDto(
                curve.Id.ToString(),
                curve.Name,
                curve.Sensor.Id,
                curve.Fans.Select(fan => fan.Id).ToArray(),
                curve.TemperatureHysteresisC,
                curve.ProbeIntervalMs,
                curve.TargetPercentage,
                curve.TargetTemperatureC,
                curve.Points.Select(point => new CurvePointDto(point.TemperatureC, point.Percentage)).ToArray()))
            .ToArray();

        var fans = app.Fans
            .Select(fan => new CurrentSnapshotMessage.FanDeviceDto(
                fan.Id,
                fan.Name,
                fan.HardwareName,
                (HardwareKindDto)fan.HardwareKind,
                ControlOf(fan.FanController),
                (FanModeDto)app.GetFanMode(fan.Id),
                fan.CurrentSpeed,
                AppliedPercentageOf(fan.FanController),
                (fan.FanController as LevelController)?.Level,
                (fan.FanController as FirmwareCurveController)?.UploadedTable?.Percentages,
                (fan.FanController as DutyController)?.RunningDuty))
            .ToArray();

        var profiles = app.ThermalProfiles
            .SelectMany(control => control.Profiles.Select(profile => new CurrentSnapshotMessage.ThermalProfileDto(
                profile.Id,
                profile.Name,
                string.Equals(profile.Id, control.ActiveProfileId, StringComparison.OrdinalIgnoreCase))))
            .ToArray();

        return new CurrentSnapshotMessage(backends, sensors, fanCurves, fans, profiles, app.IdentifiedFanId, update);
    }

    private static FanControlDto? ControlOf(FanController? controller) => controller switch
    {
        null => null,
        DutyController duty => new(ControlKindDto.Duty, duty.MaxPercent, [], [], []),
        LevelController levels => new(
            ControlKindDto.Levels,
            levels.Levels[^1].Percent,
            levels.Levels.Select(level => new FanLevelDto(level.Label, level.Percent)).ToArray(),
            [],
            []),
        FirmwareCurveController firmware => new(
            ControlKindDto.FirmwareCurve,
            firmware.Shape.MaxPercent,
            [],
            firmware.Shape.TemperaturesC,
            firmware.Shape.MinPercents),
        BoostController boost => new(ControlKindDto.Boost, boost.MaxBoostPercent, [], [], []),
        _ => throw new InvalidOperationException($"Unknown fan controller kind '{controller.GetType().Name}'."),
    };

    private static float? AppliedPercentageOf(FanController? controller) => controller switch
    {
        DutyController duty => duty.Duty,
        BoostController boost => boost.Boost,
        LevelController { Level: { } level } levels => levels.Levels[level].Percent,
        _ => null,
    };
}
