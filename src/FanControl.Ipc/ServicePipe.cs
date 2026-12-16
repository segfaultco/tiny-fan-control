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

    /// <summary>Win32 FILE_FLAG_FIRST_PIPE_INSTANCE: fails if another process already holds this pipe name.</summary>
    private const PipeOptions FirstPipeInstance = (PipeOptions)0x00080000;

    [SupportedOSPlatform("windows")]
    private static readonly Lazy<PipeSecurity> ServerSecurity = new(CreateServerSecurity);

    [SupportedOSPlatform("windows")]
    private static readonly Lazy<SecurityIdentifier[]> DefaultServiceAccounts = new(CreateServiceAccounts);

    /// <summary>Opens the service's end, for one client at a time: any user of this machine, and nobody over the network.</summary>
    /// <param name="name">The pipe's name: <see cref="Name"/>, or a test's own.</param>
    [SupportedOSPlatform("windows")]
    public static NamedPipeServerStream Listen(string name) => Listen(name, maxServerInstances: 1, firstInstanceOnly: false);

    /// <summary>
    /// Opens an instance of the service's pipe. When <paramref name="firstInstanceOnly"/> is true, creation fails if
    /// any process already owns <paramref name="name"/>, even when <paramref name="maxServerInstances"/> allows more
    /// than one concurrent client.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static NamedPipeServerStream Listen(string name, int maxServerInstances, bool firstInstanceOnly)
    {
        if (firstInstanceOnly || maxServerInstances == 1)
        {
            var options = PipeOptions.Asynchronous;
            if (firstInstanceOnly) options |= FirstPipeInstance;

            return NamedPipeServerStreamAcl.Create(
                name,
                PipeDirection.InOut,
                maxServerInstances,
                PipeTransmissionMode.Byte,
                options,
                BufferSize,
                BufferSize,
                ServerSecurity.Value);
        }

        // Subsequent instances inherit the first instance's security descriptor in Windows.
        return new NamedPipeServerStream(
            name,
            PipeDirection.InOut,
            maxServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            BufferSize,
            BufferSize);
    }

    /// <summary>
    /// Connects to the service, and not to another account's process that took the pipe's name first. Any process can do
    /// that while the service isn't listening.
    /// </summary>
    /// <param name="name">The pipe's name: <see cref="Name"/>, or a test's own.</param>
    /// <param name="cancellationToken">Ends the wait for the service, which otherwise lasts until it listens.</param>
    /// <exception cref="UnauthorizedAccessException">Thrown when another account's process has the name.</exception>
    [SupportedOSPlatform("windows")]
    public static Task<NamedPipeClientStream> ConnectAsync(string name, CancellationToken cancellationToken) =>
        ConnectAsync(name, DefaultServiceAccounts.Value, cancellationToken);

    [SupportedOSPlatform("windows")]
    private static PipeSecurity CreateServerSecurity()
    {
        var security = new PipeSecurity();
        AddRule(WellKnownSidType.NetworkSid, PipeAccessRights.FullControl, AccessControlType.Deny); // pipes are reachable from other machines
        AddRule(WellKnownSidType.AuthenticatedUserSid, PipeAccessRights.ReadWrite, AccessControlType.Allow);
        AddRule(WellKnownSidType.LocalSystemSid, PipeAccessRights.FullControl, AccessControlType.Allow);
        AddRule(WellKnownSidType.BuiltinAdministratorsSid, PipeAccessRights.FullControl, AccessControlType.Allow);
        return security;

        void AddRule(WellKnownSidType who, PipeAccessRights rights, AccessControlType type) =>
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(who, null), rights, type));
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] CreateServiceAccounts()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return
        [
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null), // owns what an elevated process creates
            identity.User!, // a service that a developer runs unelevated
        ];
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
