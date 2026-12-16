using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Asus;

/// <summary>
/// The ASUS ROG Ally and Ally X, through the ASUS System Control Interface driver. Built from public documentation of
/// the protocol (<c>.issue/hw/handhelds.md</c>) and not tested on a device yet, so it is experimental.
/// </summary>
public sealed class AllyBackend : IHardwareBackend
{
    public const string BackendId = "asus-atk";

    /// <summary>What this machine is called, or null when it is not an Ally.</summary>
    private readonly string? model;
    private readonly DrivenMark drivenMark;
    private readonly Func<IAllyFirmware?> open;

    /// <param name="options">Whether the backend may be opened.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fans may be driven.</param>
    public AllyBackend(ExperimentalOptions options, string drivenMarkPath)
        : this(options, drivenMarkPath, MachineIdentity.Current(), () => OperatingSystem.IsWindows() ? AtkAcpi.TryOpen() : null)
    {
    }

    /// <param name="options">Whether the backend may be opened.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fans may be driven.</param>
    /// <param name="machine">The machine to probe; tests pass one.</param>
    /// <param name="open">Opens the firmware; tests pass a fake.</param>
    internal AllyBackend(ExperimentalOptions options, string drivenMarkPath, MachineIdentity machine, Func<IAllyFirmware?> open)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        model = ModelOf(machine);
        drivenMark = new DrivenMark(drivenMarkPath);
        this.open = open;
    }

    public string Id => BackendId;

    public ExperimentalOptions Options { get; }

    public BackendProbe Probe() => model is null
        ? BackendProbe.Unsupported("This machine is not a ROG Ally.")
        : FirmwareProbe.Run(BackendId, model, isTested: false, Options, open);

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (model is null || open() is not { } firmware)
            throw new InvalidOperationException("This machine has no ROG Ally firmware to open.");

        return Task.FromResult<IHardwareSession>(new AllySession(firmware, model, drivenMark));
    }

    private static string? ModelOf(MachineIdentity machine)
    {
        if (!machine.Manufacturer.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase))
            return null;

        if (machine.Board.Contains("RC71L", StringComparison.OrdinalIgnoreCase))
            return "ROG Ally";

        return machine.Board.Contains("RC72L", StringComparison.OrdinalIgnoreCase) ? "ROG Ally X" : null;
    }
}
