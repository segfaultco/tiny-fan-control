using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace TinyFanControl.Ipc;

/// <summary>The named pipe the service listens on: how each end opens it, and whom it accepts at the other.</summary>
public static class ServicePipe
{
    public const string Name = "tinyfancontrol-service";

    /// <summary>
    /// Holds what one side writes until the other reads it, a whole snapshot included. Without it a write waits for its
    /// reader, and a connection deadlocks: the client is still writing its request while the service writes its hello.
    /// </summary>
    private const int BufferSize = 64 * 1024;

    private static readonly Lazy<PipeSecurity> ServerSecurity = new(() => CreateServerSecurity(Environment.IsPrivilegedProcess ? null : CurrentUser()));

    private static readonly Lazy<SecurityIdentifier[]> DefaultServiceAccounts = new(CreateServiceAccounts);

    /// <summary>Opens an instance of the service's end, for one client at a time: any user of this machine, and nobody over the network.</summary>
    /// <param name="name">The pipe's name: <see cref="Name"/>, or a test's own.</param>
    /// <param name="maxInstances">How many instances, and so clients at once, the name may have.</param>
    /// <param name="firstInstanceOnly">Whether to fail when any process has the name already, however many instances it allows.</param>
    public static NamedPipeServerStream Listen(string name, int maxInstances = 1, bool firstInstanceOnly = false)
    {
        var options = PipeOptions.Asynchronous;
        if (firstInstanceOnly) options |= PipeOptions.FirstPipeInstance;

        return NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.InOut,
            maxInstances,
            PipeTransmissionMode.Byte,
            options,
            BufferSize,
            BufferSize,
            ServerSecurity.Value);
    }

    /// <summary>
    /// Connects to the service, and not to another account's process that took the pipe's name first. Any process can do
    /// that while the service isn't listening.
    /// </summary>
    /// <param name="name">The pipe's name: <see cref="Name"/>, or a test's own.</param>
    /// <param name="cancellationToken">Ends the wait for the service, which otherwise lasts until it listens.</param>
    /// <exception cref="UnauthorizedAccessException">Thrown when another account's process has the name.</exception>
    public static Task<NamedPipeClientStream> ConnectAsync(string name, CancellationToken cancellationToken) =>
        ConnectAsync(name, DefaultServiceAccounts.Value, cancellationToken);

    /// <param name="developer">
    /// Who runs the service unelevated, and otherwise couldn't open its second instance. Null for one that is privileged, as
    /// the installed one is: a rule for its user would let that user's unelevated programs pose as the service.
    /// </param>
    internal static PipeSecurity CreateServerSecurity(SecurityIdentifier? developer)
    {
        var security = new PipeSecurity();
        AddRule(new(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny); // pipes are reachable from other machines
        AddRule(new(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow);
        AddRule(new(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow);
        AddRule(new(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow);
        if (developer is not null)
        {
            AddRule(developer, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow);
        }

        return security;

        void AddRule(SecurityIdentifier who, PipeAccessRights rights, AccessControlType type) =>
            security.AddAccessRule(new PipeAccessRule(who, rights, type));
    }

    private static SecurityIdentifier[] CreateServiceAccounts() =>
    [
        new(WellKnownSidType.LocalSystemSid, null),
        new(WellKnownSidType.BuiltinAdministratorsSid, null), // owns what an elevated process creates
        CurrentUser(), // a service that a developer runs unelevated
    ];

    private static SecurityIdentifier CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!;
    }

    internal static async Task<NamedPipeClientStream> ConnectAsync(string name, SecurityIdentifier[] owners, CancellationToken cancellationToken)
    {
        // Anonymous: whoever is on the other end can't act as this user.
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
            if (!owners.Contains(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            {
                throw new UnauthorizedAccessException("Another program has taken the TinyFanControl service's place. Restart Windows to stop it.");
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
