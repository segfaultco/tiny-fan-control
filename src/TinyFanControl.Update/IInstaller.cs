namespace TinyFanControl.Update;

/// <summary>Windows Installer.</summary>
public interface IInstaller
{
    /// <summary>
    /// Installs a package and gets msiexec's exit code. It rarely returns: Windows Installer stops this service before it
    /// replaces a file, and canceling only ends the wait for it.
    /// </summary>
    Task<int> RunAsync(string packagePath, CancellationToken cancellationToken);

    /// <summary>Waits until nothing is being installed.</summary>
    Task WaitUntilIdleAsync(CancellationToken cancellationToken);
}
