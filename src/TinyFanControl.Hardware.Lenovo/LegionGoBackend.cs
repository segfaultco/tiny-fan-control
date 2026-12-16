using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Lenovo;

/// <summary>
/// The Lenovo Legion Go, through the WMI classes its firmware publishes. Built from public documentation of the
/// protocol (<c>.issue/hw/handhelds.md</c>) and not tested on a device yet, so it is experimental.
/// </summary>
public sealed class LegionGoBackend : IHardwareBackend
{
    public const string BackendId = "lenovo-wmi";

    private readonly LegionGoModel? model;
    private readonly DrivenMark drivenMark;
    private readonly Func<ILegionGoFirmware?> open;

    /// <param name="options">Whether the backend may be opened.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fan may be driven.</param>
    public LegionGoBackend(ExperimentalOptions options, string drivenMarkPath)
        : this(options, drivenMarkPath, MachineIdentity.Current(), () => OperatingSystem.IsWindows() ? LegionGoWmi.TryOpen() : null)
    {
    }

    /// <param name="options">Whether the backend may be opened.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fan may be driven.</param>
    /// <param name="machine">The machine to probe; tests pass one.</param>
    /// <param name="open">Opens the firmware; tests pass a fake.</param>
    internal LegionGoBackend(ExperimentalOptions options, string drivenMarkPath, MachineIdentity machine, Func<ILegionGoFirmware?> open)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        model = LegionGoModel.Of(machine);
        drivenMark = new DrivenMark(drivenMarkPath);
        this.open = open;
    }

    public string Id => BackendId;

    public ExperimentalOptions Options { get; }

    public BackendProbe Probe() => model is null
        ? BackendProbe.Unsupported("This machine is not a Legion Go.")
        : FirmwareProbe.Run(BackendId, model.Name, isTested: false, Options, open);

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (model is null || open() is not { } firmware)
            throw new InvalidOperationException("This machine has no Legion Go firmware to open.");

        return Task.FromResult<IHardwareSession>(new LegionGoSession(firmware, model, drivenMark));
    }
}
