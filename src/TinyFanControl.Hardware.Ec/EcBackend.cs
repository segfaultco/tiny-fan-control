using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec;

/// <summary>
/// A laptop fan in the embedded controller, through PawnIO. It opens the controller only where the policy lets it: a
/// built-in profile validated for this machine, or the profile its user made with discovery (<see cref="EcPolicy"/>).
/// Elsewhere it reports why, and reaches nothing.
/// </summary>
/// <remarks>
/// The controller keeps a fan level until something writes another, also after the service dies: the driven mark lets the
/// next start hand the fan back.
/// </remarks>
public sealed class EcBackend : IHardwareBackend
{
    public const string BackendId = "ec";

    private readonly MachineIdentity machine;
    private readonly DrivenMark drivenMark;
    private readonly IEcStore store;
    private readonly Func<EcFirmware?> firmware;
    private readonly Func<byte, IEmbeddedController?> open;
    private readonly IReadOnlyList<IBuiltInProfile> profiles;
    private readonly Lock probedLock = new();

    /// <summary>What the last probe authorized and opened, for the open that follows it.</summary>
    private (EcAuthority Authority, string Reason, IEmbeddedController Controller)? probed;

    /// <param name="options">Kept for the configuration every backend has. It grants nothing here.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fan may be driven.</param>
    /// <param name="store">Persists the user's opt-in choice, device profile, and test crash-recovery mark.</param>
    public EcBackend(ExperimentalOptions options, string drivenMarkPath, IEcStore store)
        : this(options, drivenMarkPath, store, MachineIdentity.Current(), EcFirmware.OfThisMachine, PawnIoEmbeddedController.TryOpen, BuiltInProfiles.All)
    {
    }

    /// <param name="options">Kept for the configuration every backend has. It grants nothing here.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fan may be driven.</param>
    /// <param name="store">Persists the user's opt-in choice, device profile, and test crash-recovery mark.</param>
    /// <param name="machine">The machine to probe; tests pass one.</param>
    /// <param name="firmware">Reads what the firmware declares; tests pass one.</param>
    /// <param name="open">Opens the embedded controller, reading the register it is given to tell; tests pass a fake.</param>
    /// <param name="profiles">The built-in profiles; tests pass validated ones.</param>
    internal EcBackend(
        ExperimentalOptions options,
        string drivenMarkPath,
        IEcStore store,
        MachineIdentity machine,
        Func<EcFirmware?> firmware,
        Func<byte, IEmbeddedController?> open,
        IReadOnlyList<IBuiltInProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        Options = options;
        this.machine = machine;
        drivenMark = new DrivenMark(drivenMarkPath);
        this.store = store;
        this.firmware = firmware;
        this.open = open;
        this.profiles = profiles;
    }

    public string Id => BackendId;

    public ExperimentalOptions Options { get; }

    /// <summary>Checks that the policy lets the service in and that the controller answers. Keeps both for <see cref="OpenAsync"/>.</summary>
    public BackendProbe Probe()
    {
        Keep(null);
        var (authority, reason) = Authorize();
        if (authority is null)
            return BackendProbe.Unsupported(reason);

        if (open(authority.Profile.Fan.RpmRegister) is not { } controller)
            return BackendProbe.Unsupported($"Windows can't reach this {authority.Profile.Name}'s embedded controller.");

        Keep((authority, reason, controller));
        return BackendProbe.Supported(reason);
    }

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (authority, reason, controller) = Take() ?? Authorized();
        return Task.FromResult<IHardwareSession>(new EcSession(controller, authority.SessionProfile, authority.Source, drivenMark, store, reason));
    }

    /// <summary>What the service may do here, with why. A saved choice or profile that doesn't fit only adds to the why.</summary>
    private (EcAuthority? Authority, string Reason) Authorize()
    {
        var (selection, problem) = store.RehydrateSelection();
        var (device, unusable) = store.RehydrateDeviceProfile();
        var (authority, reason) = EcPolicy.Authorize(machine, firmware(), profiles, selection, device);
        var problems = string.Join(" ", new[] { problem, unusable }.OfType<string>());
        return (authority, problems.Length == 0 ? reason : $"{problems} {reason}");
    }

    /// <summary>Authorizes and opens anew, for an open no probe came just before.</summary>
    private (EcAuthority, string, IEmbeddedController) Authorized()
    {
        var (authority, reason) = Authorize();
        if (authority is null)
            throw new InvalidOperationException(reason);

        var controller = open(authority.Profile.Fan.RpmRegister) ?? throw new InvalidOperationException("Windows can't reach this machine's embedded controller.");
        return (authority, reason, controller);
    }

    private void Keep((EcAuthority, string, IEmbeddedController)? kept)
    {
        lock (probedLock)
        {
            probed?.Controller.Dispose();
            probed = kept;
        }
    }

    private (EcAuthority Authority, string Reason, IEmbeddedController Controller)? Take()
    {
        lock (probedLock)
        {
            var kept = probed;
            probed = null;
            return kept;
        }
    }
}
