using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Dell;

/// <summary>
/// Dell laptops, through the WMI interfaces of their firmware (<c>.issue/hw/dell.md</c>). Tested on an XPS 15 9500; any
/// other Dell is experimental.
/// </summary>
public sealed class DellBackend : IHardwareBackend
{
    public const string BackendId = "dell-wmi";

    private const string TestedModel = "XPS 15 9500";

    private readonly MachineIdentity machine;
    private readonly DrivenMark drivenMark;
    private readonly Func<IDellFirmware?> open;

    /// <param name="options">Whether the backend may be opened on a Dell it wasn't tested on.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fans may be driven.</param>
    public DellBackend(ExperimentalOptions options, string drivenMarkPath)
        : this(options, drivenMarkPath, MachineIdentity.Current(), () => OperatingSystem.IsWindows() ? DellWmi.TryOpen() : null)
    {
    }

    /// <param name="options">Whether the backend may be opened on a Dell it wasn't tested on.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fans may be driven.</param>
    /// <param name="machine">The machine to probe; tests pass one.</param>
    /// <param name="open">Opens the firmware; tests pass a fake.</param>
    internal DellBackend(ExperimentalOptions options, string drivenMarkPath, MachineIdentity machine, Func<IDellFirmware?> open)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        this.machine = machine;
        drivenMark = new DrivenMark(drivenMarkPath);
        this.open = open;
    }

    public string Id => BackendId;

    public ExperimentalOptions Options { get; }

    private bool IsDell => machine.Manufacturer.StartsWith("Dell", StringComparison.OrdinalIgnoreCase);

    public BackendProbe Probe() => IsDell
        ? FirmwareProbe.Run(BackendId, $"Dell {machine.Product}", isTested: machine.Product == TestedModel, Options, open)
        : BackendProbe.Unsupported("This machine is not a Dell.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsDell || open() is not { } firmware)
            throw new InvalidOperationException("This machine has no Dell firmware to open.");

        return Task.FromResult<IHardwareSession>(new DellSession(firmware, machine.Product, drivenMark));
    }
}
