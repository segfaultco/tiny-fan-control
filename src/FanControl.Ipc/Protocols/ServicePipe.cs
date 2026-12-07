using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace FanControl.Ipc;

/// <summary>The named pipe the service listens on.</summary>
public static class ServicePipe
{
    public const string Name = "fancontrol-service";

    /// <summary>
    /// Connects to the service, and not to another account's process that took the pipe's name first. Any process can do
    /// that while the service isn't listening.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Thrown when another account's process has the name.</exception>
    [SupportedOSPlatform("windows")]
    public static Task<NamedPipeClientStream> ConnectAsync(CancellationToken cancellationToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier[] serviceAccounts =
        [
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null), // owns what an elevated process creates
            identity.User!, // a service that a developer runs unelevated
        ];

        return ConnectAsync(Name, serviceAccounts, cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<NamedPipeClientStream> ConnectAsync(string name, SecurityIdentifier[] owners, CancellationToken cancellationToken)
    {
        // Anonymous: whoever is on the other end can't act as this user.
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
            if (!owners.Contains(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            {
                throw new UnauthorizedAccessException("Another program has taken the Fan Control service's place. Restart Windows to stop it.");
            }

            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
