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
}
