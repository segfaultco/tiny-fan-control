using System.Threading.Channels;

namespace FanControl.Update;

/// <summary>Looks for releases, and installs one when a user asks for it.</summary>
/// <remarks>
/// One loop does all the work, one thing at a time; the clients and the clock only ask it to. Whatever goes wrong ends up in
/// <see cref="Status"/> and nowhere else: a failed update is no reason to stop driving the fans.
/// </remarks>
public sealed class UpdateEngine
{
    /// <summary>Not while the PC starts, when the disk is busy and the network may not be there yet.</summary>
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(5);

    internal static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    /// <summary>Far longer than the end of an install takes. What is still being installed then is something else.</summary>
    internal static readonly TimeSpan InstallPatience = TimeSpan.FromMinutes(15);

    private readonly IReleaseSource source;
    private readonly IInstaller installer;
    private readonly ITrayApp trayApp;
    private readonly IUpdateStateStore store;
    private readonly ManifestVerifier verifier;
    private readonly InstalledProduct installed;
    private readonly TimeProvider time;

    private readonly Channel<Func<CancellationToken, Task>> requests = Channel.CreateUnbounded<Func<CancellationToken, Task>>();

    /// <summary>Guards the state and the status, which clients change too.</summary>
    private readonly Lock gate = new();

    private UpdateState state;
    private volatile UpdateStatus status;

    public UpdateEngine(
        IReleaseSource source,
        IInstaller installer,
        ITrayApp trayApp,
        IUpdateStateStore store,
        ManifestVerifier verifier,
        InstalledProduct installed,
        TimeProvider time)
    {
        this.source = source;
        this.installer = installer;
        this.trayApp = trayApp;
        this.store = store;
        this.verifier = verifier;
        this.installed = installed;
        this.time = time;

        state = store.Load();
        status = new UpdateStatus(state.Target is null ? UpdatePhase.Idle : UpdatePhase.Finishing, installed.Version, state.AutomaticChecks);
    }

    public UpdateStatus Status => status;

    /// <summary>Looks for a newer release soon. Ignored while busy.</summary>
    public void RequestCheck() => Request(
        idle => idle with { Phase = UpdatePhase.Checking, CheckError = null },
        FindUpdateAsync);

    /// <summary>Installs the latest release soon, if it is newer. Ignored while busy.</summary>
    public void RequestInstall() => Request(
        idle => idle with { Phase = UpdatePhase.Downloading, Percent = 0, JustUpdated = false, InstallError = null },
        InstallAsync);

    /// <summary>Whether to look for updates without being asked, for everyone on this PC.</summary>
    public void SetAutomaticChecks(bool on)
    {
        Save(current => current with { AutomaticChecks = on });
        Change(current => current with { AutomaticChecks = on });
    }

    /// <summary>Does what is asked, until canceled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (state.Target is { } target)
            await DoAsync(token => FinishInstallAsync(target, token), cancellationToken).ConfigureAwait(false);

        using var timer = time.CreateTimer(_ => CheckOnSchedule(), null, FirstCheck, CheckInterval);
        await foreach (var work in requests.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            await DoAsync(work, cancellationToken).ConfigureAwait(false);
    }

    private void CheckOnSchedule()
    {
        if (status.AutomaticChecks)
            RequestCheck();
    }

    /// <summary>The status changes at once, so a client sees what it asked for in the answer, and nobody else gets to ask.</summary>
    private void Request(Func<UpdateStatus, UpdateStatus> start, Func<CancellationToken, Task> work)
    {
        lock (gate)
        {
            if (status.Phase is not UpdatePhase.Idle)
                return;

            status = start(status);
        }

        requests.Writer.TryWrite(work);
    }

    /// <summary>The one place where anything that fails is caught.</summary>
    private async Task DoAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        try
        {
            await work(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested(); // it fails because the service stops

            var reason = exception is OperationCanceledException ? "It took too long." : exception.Message;
            Change(current => current.Phase is UpdatePhase.Checking
                ? current with { CheckError = reason }
                : current with { InstallError = reason });
        }

        Change(current => current with { Phase = UpdatePhase.Idle });
    }

    /// <summary>Gets the latest release, if there is one for this kind of PC that is newer than what is installed.</summary>
    private async Task<(Version Version, PackageEntry Package)?> FindUpdateAsync(CancellationToken cancellationToken)
    {
        var release = verifier.Verify(await source.GetLatestAsync(cancellationToken).ConfigureAwait(false));

        // Never an older one: anyone who can make this service see an old release, signature and all, could bring its bugs back.
        var package = release.Version > installed.Version ? release.Packages.GetValueOrDefault(installed.Rid) : null;

        Change(current => current with
        {
            Available = package is null ? null : release.Version,
            CheckError = null,
            LastChecked = time.GetUtcNow(),
        });
        return package is null ? null : (release.Version, package);
    }

    private async Task InstallAsync(CancellationToken cancellationToken)
    {
        // Again, because the release may have been withdrawn since the last check.
        var (version, package) = await FindUpdateAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("There is no newer version to install.");

        var packagePath = await source
            .DownloadAsync(package, percent => Change(current => current with { Percent = percent }), cancellationToken)
            .ConfigureAwait(false);

        // Before the app learns that it must close. This service doesn't see the install end: its next start does.
        var users = trayApp.GetUsers();
        Save(current => current with { Target = version, ReopenFor = users });
        Change(current => current with { Phase = UpdatePhase.Installing });

        var restartPending = false;
        try
        {
            await trayApp.CloseAsync(cancellationToken).ConfigureAwait(false);
            var exitCode = await installer.RunAsync(packagePath, cancellationToken).ConfigureAwait(false);

            // Still here, so Windows Installer gave up before it stopped this service, or leaves the rest to a restart.
            restartPending = exitCode is ExitCode.Success or ExitCode.RestartStarted or ExitCode.RestartNeeded;
            Change(current => current with
            {
                InstallError = exitCode switch
                {
                    _ when restartPending => $"Restart Windows to finish installing version {version}.",
                    ExitCode.AnotherInstall => "Windows is installing something else. Try again when it is done.",
                    _ => $"Windows Installer couldn't install version {version} (error {exitCode}).",
                },
            });
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested) // otherwise it is being installed
                await EndInstallAsync(restartPending ? version : null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Finds out how the install went that an earlier run of this service started. It may not be over: Windows Installer
    /// starts the new service before it is done, and can still fail and put the old one back.
    /// </summary>
    private async Task FinishInstallAsync(Version target, CancellationToken cancellationToken)
    {
        using var patience = new CancellationTokenSource(InstallPatience, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(patience.Token, cancellationToken);
        try
        {
            await installer.WaitUntilIdleAsync(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // What runs now is what stays.
        }

        Change(current => installed.Version >= target
            ? current with { JustUpdated = true }
            : current with { InstallError = $"Version {target} wasn't installed. Fan Control is still on version {installed.Version}." });
        await EndInstallAsync(target: null, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="target">The version that the next start of this service should find, if any.</param>
    private async Task EndInstallAsync(Version? target, CancellationToken cancellationToken)
    {
        var users = state.ReopenFor ?? [];
        Change(current => current with { Phase = UpdatePhase.Finishing }); // or the app would close itself again
        try
        {
            Save(current => current with { Target = target, ReopenFor = null });
        }
        finally
        {
            // Even if we couldn't clear the saved state, the users still need their app back.
            source.DeletePackage();
            await trayApp.ReopenAsync(users, cancellationToken).ConfigureAwait(false);
        }
    }

    private void Save(Func<UpdateState, UpdateState> change)
    {
        lock (gate)
        {
            var changed = change(state);
            store.Save(changed);
            state = changed;
        }
    }

    private void Change(Func<UpdateStatus, UpdateStatus> change)
    {
        lock (gate)
            status = change(status);
    }

    /// <summary>Those of msiexec's that mean something other than that it failed.</summary>
    private static class ExitCode
    {
        public const int Success = 0;
        public const int AnotherInstall = 1618;
        public const int RestartStarted = 1641;
        public const int RestartNeeded = 3010;
    }
}
