using System.Threading;
using System.Threading.Tasks;
using FanControl.Ipc;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>The service's IPC surface. Every call answers with a fresh snapshot.</summary>
public interface IDaemonClient
{
    Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken);

    Task<CurrentSnapshotMessage> AttachCurveAsync(string fanId, FanCurve curve, CancellationToken cancellationToken);

    Task<CurrentSnapshotMessage> DetachCurveAsync(string fanId, CancellationToken cancellationToken);
}
