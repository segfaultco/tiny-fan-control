using System.Runtime.CompilerServices;
using TinyFanControl.App;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Ipc;

namespace TinyFanControl.Service;

/// <summary>What the service tells its clients about the app, as one snapshot.</summary>
public static class Snapshots
{
    /// <summary>
    /// Each discovery status's DTO. A status is replaced, never changed, and clients ask for a snapshot every second or
    /// two while it stays the same for minutes, so it is mapped once; the DTO goes with the status.
    /// </summary>
    private static readonly ConditionalWeakTable<DiscoveryStatus, DiscoveryDto> Discoveries = new();

    /// <summary>Each header check status's DTO, mapped once for the same reason.</summary>
    private static readonly ConditionalWeakTable<HeaderCheckStatus, HeaderCheckDto> HeaderChecks = new();

    /// <summary>Static controller capabilities never change after creation, so map each once.</summary>
    private static readonly ConditionalWeakTable<FanController, FanControlDto> Controls = new();

    /// <summary>Curve definitions are immutable, so their fan id lists and point arrays are mapped once.</summary>
    private static readonly ConditionalWeakTable<FanCurve, CachedCurveStatic> CurveStatic = new();

    private sealed record CachedCurveStatic(string[] FanIds, CurvePointDto[] Points);

    /// <summary>Backend status lists are replaced only when a backend opens, reopens, or changes failure state.</summary>
    private static readonly ConditionalWeakTable<IReadOnlyCollection<BackendStatus>, CurrentSnapshotMessage.BackendDto[]> BackendLists = new();

    /// <param name="update">What the updater tells, if there is one.</param>
    public static CurrentSnapshotMessage Of(ITinyFanControlApp app, UpdateStatusDto? update = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        var backends = BackendLists.GetValue(app.Backends, MapBackends);

        var appSensors = app.TemperatureSensors;
        var sensors = appSensors.Count == 0 ? [] : new CurrentSnapshotMessage.TemperatureSensorDto[appSensors.Count];
        var index = 0;
        foreach (var sensor in appSensors)
        {
            sensors[index++] = new CurrentSnapshotMessage.TemperatureSensorDto(
                sensor.Id,
                sensor.Name,
                sensor.HardwareName,
                (HardwareKindDto)sensor.HardwareKind,
                sensor.CurrentTemperature,
                app.RecentReadings(sensor.Id));
        }

        var appCurves = app.FanCurves;
        var fanCurves = appCurves.Count == 0 ? [] : new CurrentSnapshotMessage.FanCurveDto[appCurves.Count];
        index = 0;
        foreach (var curve in appCurves)
        {
            var (fanIds, points) = CurveStatic.GetValue(curve, MapCurveStatic);
            fanCurves[index++] = new CurrentSnapshotMessage.FanCurveDto(
                curve.IdString,
                curve.Name,
                curve.Sensor.Id,
                fanIds,
                curve.TemperatureHysteresisC,
                curve.ProbeIntervalMs,
                curve.TargetPercentage,
                curve.TargetTemperatureC,
                points);
        }

        var appFans = app.Fans;
        var fans = appFans.Count == 0 ? [] : new CurrentSnapshotMessage.FanDeviceDto[appFans.Count];
        index = 0;
        foreach (var fan in appFans)
        {
            fans[index++] = new CurrentSnapshotMessage.FanDeviceDto(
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
                (fan.FanController as DutyController)?.RunningDuty,
                app.RecentReadings(fan.Id));
        }

        var appProfiles = app.ThermalProfiles;
        var profileCount = 0;
        foreach (var control in appProfiles) profileCount += control.Profiles.Count;
        var profiles = profileCount == 0 ? [] : new CurrentSnapshotMessage.ThermalProfileDto[profileCount];
        index = 0;
        foreach (var control in appProfiles)
        {
            var controlProfiles = control.Profiles;
            for (var i = 0; i < controlProfiles.Count; i++)
            {
                var profile = controlProfiles[i];
                profiles[index++] = new CurrentSnapshotMessage.ThermalProfileDto(
                    profile.Id,
                    profile.Name,
                    string.Equals(profile.Id, control.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
            }
        }

        return new CurrentSnapshotMessage(
            backends,
            sensors,
            fanCurves,
            fans,
            profiles,
            app.IdentifiedFanId,
            update,
            DiscoveryOf(app.Discovery),
            HeaderChecks.GetValue(app.HeaderCheck, Map));
    }

    private static CurrentSnapshotMessage.BackendDto[] MapBackends(IReadOnlyCollection<BackendStatus> source)
    {
        if (source.Count == 0) return [];
        var result = new CurrentSnapshotMessage.BackendDto[source.Count];
        var index = 0;
        foreach (var backend in source)
        {
            result[index++] = new CurrentSnapshotMessage.BackendDto(backend.Id, (ProbeResultDto)backend.Probe.Result, backend.Probe.Reason);
        }

        return result;
    }

    private static CachedCurveStatic MapCurveStatic(FanCurve curve)
    {
        var fans = curve.Fans;
        var fanIds = fans.Count == 0 ? [] : new string[fans.Count];
        for (var i = 0; i < fans.Count; i++) fanIds[i] = fans[i].Id;

        var rawPoints = curve.Points;
        var points = rawPoints.Count == 0 ? [] : new CurvePointDto[rawPoints.Count];
        for (var i = 0; i < rawPoints.Count; i++) points[i] = new CurvePointDto(rawPoints[i].TemperatureC, rawPoints[i].Percentage);

        return new CachedCurveStatic(fanIds, points);
    }

    private static DiscoveryDto? DiscoveryOf(DiscoveryStatus? status) => status is null ? null : Discoveries.GetValue(status, Map);

    private static DiscoveryDto Map(DiscoveryStatus status) =>
        new(
            (DiscoveryStateDto)status.State,
            status.Progress is { } progress ? new DiscoveryProgressDto(progress.Phase, progress.Fraction, progress.Text, progress.Writing) : null,
            status.Candidates
                .Select(candidate => new DiscoveryCandidateDto(
                    candidate.Index,
                    candidate.Summary,
                    candidate.Kind,
                    candidate.Explanation,
                    candidate.Evidence,
                    candidate.TestSteps,
                    candidate.Caution,
                    candidate.OnAccept,
                    candidate.TestPassed))
                .ToArray(),
            status.Notes,
            status.LastTest is { } test
                ? new DiscoveryTestDto(
                    test.Candidate,
                    test.Passed,
                    test.Summary,
                    test.Levels.Select(level => new DiscoveryLevelSpeedDto(level.Label, level.Rpm)).ToArray(),
                    test.HandedBack)
                : null,
            status.AcceptedCandidate,
            status.Error);

    private static HeaderCheckDto Map(HeaderCheckStatus status) =>
        new(
            (HeaderCheckStateDto)status.State,
            status.Fans.Select(fan => new HeaderCheckFanDto(fan.FanId, (HeaderCheckOutcomeDto)fan.Outcome)).ToArray());

    private static FanControlDto? ControlOf(FanController? controller) => controller is null ? null : Controls.GetValue(controller, MapControl);

    private static FanControlDto MapControl(FanController controller) => controller switch
    {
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
