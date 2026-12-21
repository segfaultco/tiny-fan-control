namespace TinyFanControl.Ipc;

/// <summary>
/// The service's IPC surface, for the app and the command line. A call answers with a fresh snapshot, or throws a
/// <see cref="DaemonException"/> that says why not.
/// </summary>
public interface IDaemonClient
{
    Task<CurrentSnapshotMessage> GetSnapshotAsync(CancellationToken cancellationToken);

    /// <summary>Creates the curve, or replaces the one with the same id. Its fans leave any other curve.</summary>
    Task<CurrentSnapshotMessage> SaveCurveAsync(SaveFanCurveMessage curve, CancellationToken cancellationToken);

    Task<CurrentSnapshotMessage> DeleteCurveAsync(string curveId, CancellationToken cancellationToken);

    /// <summary>Leaves a fan to its firmware (Auto), or lets its curve drive it again (Curve).</summary>
    Task<CurrentSnapshotMessage> SetFanModeAsync(string fanId, FanModeDto mode, CancellationToken cancellationToken);

    /// <summary>Switches the firmware to a thermal profile; the service selects it again after every start and resume.</summary>
    Task<CurrentSnapshotMessage> SetThermalProfileAsync(string profileId, CancellationToken cancellationToken);

    /// <summary>Runs a fan at full speed for up to a minute, so that someone can tell which one it is. Null ends it now.</summary>
    Task<CurrentSnapshotMessage> IdentifyFanAsync(string? fanId, CancellationToken cancellationToken);

    /// <summary>
    /// Looks for a newer version, which the snapshots' <see cref="CurrentSnapshotMessage.Update"/> then tells about. Ignored
    /// while the service is at an update already. This and the next two throw when that is null.
    /// </summary>
    Task<CurrentSnapshotMessage> CheckForUpdatesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Downloads and installs the latest version, if it is newer. The service closes the app for it, and opens it again
    /// afterwards. Ignored while the service is at an update already.
    /// </summary>
    Task<CurrentSnapshotMessage> InstallUpdateAsync(CancellationToken cancellationToken);

    /// <summary>Turns the checks for updates that nobody asked for on or off, for everyone on this PC.</summary>
    Task<CurrentSnapshotMessage> SetUpdateChecksAsync(bool automatic, CancellationToken cancellationToken);

    /// <summary>
    /// Starts looking for the machine's fan controls, in the background; the snapshot's
    /// <see cref="CurrentSnapshotMessage.Discovery"/> tells how it goes. It reads the firmware's tables and writes nothing.
    /// </summary>
    Task<CurrentSnapshotMessage> StartDiscoveryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Starts testing a candidate's control, in the background: every fan goes back to its firmware until the test ends,
    /// within twelve minutes, and the candidate's fan runs at full speed, then at each of its levels.
    /// </summary>
    Task<CurrentSnapshotMessage> TestDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken);

    /// <summary>Saves a candidate, a control only once its test passed, and opens its backend again so that its fan appears.</summary>
    Task<CurrentSnapshotMessage> AcceptDiscoveryCandidateAsync(int candidate, CancellationToken cancellationToken);

    /// <summary>Stops a search or test. Check the last test's HandedBack flag for a failed restoration.</summary>
    Task<CurrentSnapshotMessage> CancelDiscoveryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Starts checking the fan headers, in the background; the snapshot's <see cref="CurrentSnapshotMessage.HeaderCheck"/>
    /// tells how it goes. Each fan that can be driven but reads 0 RPM runs at full speed for up to six seconds, one at a
    /// time, then goes back to its curve.
    /// </summary>
    Task<CurrentSnapshotMessage> StartHeaderCheckAsync(CancellationToken cancellationToken);

    /// <summary>Stops a check of the fan headers, once the fan it runs is handed back.</summary>
    Task<CurrentSnapshotMessage> CancelHeaderCheckAsync(CancellationToken cancellationToken);

    /// <summary>
    /// What the service tells about itself and the hardware, as text for someone to diagnose a problem with. It reads all
    /// the hardware for this, which can take seconds. The one call that doesn't answer with a snapshot.
    /// </summary>
    Task<string> GetDiagnosticsAsync(CancellationToken cancellationToken);
}
