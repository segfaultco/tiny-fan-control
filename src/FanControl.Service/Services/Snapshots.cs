using FanControl.App.Abstractions;
using FanControl.Core.Models;
using FanControl.Ipc;

namespace FanControl.Service;

/// <summary>What the service tells its clients about the app, as one snapshot.</summary>
public static class Snapshots
{
    public static CurrentSnapshotMessage Of(IFanControlApp app)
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
                sensor.CurrentTemperature,
                sensor.ProbeIntervalMs))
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
                curve.Points.Select(point => new CurvePointDto(point.TemperatureC, point.Percentage)).ToArray()))
            .ToArray();

        var fans = app.Fans
            .Select(fan => new CurrentSnapshotMessage.FanDeviceDto(
                fan.Id,
                fan.Name,
                fan.HardwareName,
                (HardwareKindDto)fan.HardwareKind,
                BackendIdOf(fan.Id),
                ControlOf(fan.FanController),
                (FanModeDto)app.GetFanMode(fan.Id),
                fan.CurrentSpeed,
                AppliedPercentageOf(fan.FanController),
                (fan.FanController as LevelController)?.Level,
                (fan.FanController as FirmwareCurveController)?.UploadedTable?.Percentages))
            .ToArray();

        var profiles = app.ThermalProfiles
            .SelectMany(control => control.Profiles.Select(profile => new CurrentSnapshotMessage.ThermalProfileDto(
                profile.Id,
                profile.Name,
                string.Equals(profile.Id, control.ActiveProfileId, StringComparison.OrdinalIgnoreCase))))
            .ToArray();

        return new CurrentSnapshotMessage(backends, sensors, fanCurves, fans, profiles);
    }

    /// <summary>A device id is its backend's id, a colon, then the backend's own id for the device.</summary>
    private static string BackendIdOf(string deviceId) => deviceId[..Math.Max(deviceId.IndexOf(':'), 0)];

    private static FanControlDto? ControlOf(FanController? controller) => controller switch
    {
        null => null,
        DutyController duty => new(ControlKindDto.Duty, duty.MinPercent, duty.MaxPercent, duty.StepPercent, [], [], [], null),
        LevelController levels => new(
            ControlKindDto.Levels,
            levels.Levels[0].Percent,
            levels.Levels[^1].Percent,
            0f,
            levels.Levels.Select(level => new FanLevelDto(level.Label, level.Percent)).ToArray(),
            [],
            [],
            null),
        FirmwareCurveController firmware => new(
            ControlKindDto.FirmwareCurve,
            firmware.Shape.MinPercent,
            firmware.Shape.MaxPercent,
            0f,
            [],
            firmware.Shape.TemperaturesC,
            firmware.Shape.MinPercents,
            firmware.Shape.SensorId),
        BoostController boost => new(ControlKindDto.Boost, 0f, boost.MaxBoostPercent, 0f, [], [], [], null),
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
