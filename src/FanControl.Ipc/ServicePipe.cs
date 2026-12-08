using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FanControl.Ipc;

/// <summary>The named pipe the service listens on: how each end opens it, and whom it accepts at the other.</summary>
public static class ServicePipe
{
    public const string Name = "fancontrol-service";

    /// <summary>
    /// Holds what one side writes until the other reads it, a whole snapshot included. Without it a write waits for its
    /// reader, and a connection deadlocks: the client is still writing its request while the service writes its hello.
    /// </summary>
    private const int BufferSize = 64 * 1024;

    /// <summary>Opens the service's end, for one client at a time: any user of this machine, and nobody over the network.</summary>
    /// <param name="name">The pipe's name: <see cref="Name"/>, or a test's own.</param>
    [SupportedOSPlatform("windows")]
    public static NamedPipeServerStream Listen(string name)
    {
        var security = new PipeSecurity();
        AddRule(WellKnownSidType.NetworkSid, PipeAccessRights.FullControl, AccessControlType.Deny); // pipes are reachable from other machines
        AddRule(WellKnownSidType.AuthenticatedUserSid, PipeAccessRights.ReadWrite, AccessControlType.Allow);
        AddRule(WellKnownSidType.LocalSystemSid, PipeAccessRights.FullControl, AccessControlType.Allow);
        AddRule(WellKnownSidType.BuiltinAdministratorsSid, PipeAccessRights.FullControl, AccessControlType.Allow);

        return NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.InOut,
            1, // only this one: .NET then refuses to join a pipe that another process created
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            BufferSize,
            BufferSize,
            security);

        void AddRule(WellKnownSidType who, PipeAccessRights rights, AccessControlType type) =>
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(who, null), rights, type));
    }

    /// <summary>
    /// Connects to the service, and not to another account's process that took the pipe's name first. Any process can do
    /// that while the service isn't listening.
    /// </summary>
    /// <param name="name">The pipe's name: <see cref="Name"/>, or a test's own.</param>
    /// <param name="cancellationToken">Ends the wait for the service, which otherwise lasts until it listens.</param>
    /// <exception cref="UnauthorizedAccessException">Thrown when another account's process has the name.</exception>
    [SupportedOSPlatform("windows")]
    public static Task<NamedPipeClientStream> ConnectAsync(string name, CancellationToken cancellationToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier[] serviceAccounts =
        [
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null), // owns what an elevated process creates
            identity.User!, // a service that a developer runs unelevated
        ];

        return ConnectAsync(name, serviceAccounts, cancellationToken);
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
