using System.Diagnostics;
using TinyFanControl.Update;

namespace TinyFanControl.Service.Updates;

/// <param name="logPath">Where the log of the last install goes: a place where only administrators can write.</param>
internal sealed class MsiexecInstaller(string logPath) : IInstaller
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>Windows Installer owns it while it installs anything, and lets go of it when the install is final.</summary>
    internal string MutexName { get; init; } = @"Global\_MSIExecute";

    public async Task<int> RunAsync(string packagePath, CancellationToken cancellationToken)
    {
        using var msiexec = Process.Start(StartInfo(packagePath))!;

        // Canceled when this service stops, which is what the install does first. It is left to go on.
        await msiexec.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return msiexec.ExitCode;
    }

    public async Task WaitUntilIdleAsync(CancellationToken cancellationToken)
    {
        while (IsBusy())
            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>By its full path, so that no other msiexec.exe is found first, and with each argument quoted by .NET.</remarks>
    internal ProcessStartInfo StartInfo(string packagePath) => new(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
    {
        ArgumentList = { "/i", packagePath, "/qn", "/norestart", "/l*v", logPath },
    };

    private bool IsBusy()
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName, out var mutex))
                return false;

            using (mutex)
            {
                try
                {
                    if (!mutex.WaitOne(0))
                        return true;
                }
                catch (AbandonedMutexException)
                {
                    // Ours as well: whoever owned it has ended.
                }

                mutex.ReleaseMutex();
                return false;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return true; // it is there, for others
        }
    }
}
