using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>The service's IPC surface. Every call answers with a fresh snapshot.</summary>
public interface IDaemonClient
{
    Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken);

    /// <summary>Creates the curve with <paramref name="curveId"/>, or replaces it. Its fans leave any other curve.</summary>
    Task<CurrentSnapshotMessage> SaveCurveAsync(string curveId, FanCurve curve, CancellationToken cancellationToken);

    Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken);

    /// <summary>Leaves a fan to its firmware (Auto), or lets its curve drive it again (Curve).</summary>
    Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken);

    /// <summary>Switches the firmware to a thermal profile; the service selects it again after every start and resume.</summary>
    Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken);

    /// <summary>Runs a fan at full speed for up to a minute, so that someone can tell which one it is. Null ends it now.</summary>
    Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken);
}
