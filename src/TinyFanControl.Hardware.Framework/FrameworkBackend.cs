using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Framework;

/// <summary>
/// Framework laptops, through their ChromeOS embedded controller and Framework's CrosEC driver
/// (<c>.issue/hw/framework.md</c>). Not tested on a Framework yet, so it stays experimental on every one.
/// </summary>
public sealed class FrameworkBackend : IHardwareBackend
{
    public const string BackendId = "framework-ec";

    private readonly MachineIdentity machine;
    private readonly DrivenMark drivenMark;
    private readonly Func<ICrosEc?> open;

    /// <param name="options">Whether the backend may be opened on a Framework it wasn't tested on.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fans may be driven.</param>
    public FrameworkBackend(ExperimentalOptions options, string drivenMarkPath)
        : this(options, drivenMarkPath, MachineIdentity.Current(), () => OperatingSystem.IsWindows() ? CrosEcDriver.TryOpen() : null)
    {
    }

    /// <param name="options">Whether the backend may be opened on a Framework it wasn't tested on.</param>
    /// <param name="drivenMarkPath">The file that remembers, across a crash, that the fans may be driven.</param>
    /// <param name="machine">The machine to probe; tests pass one.</param>
    /// <param name="open">Opens the embedded controller; tests pass a fake.</param>
    internal FrameworkBackend(ExperimentalOptions options, string drivenMarkPath, MachineIdentity machine, Func<ICrosEc?> open)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        this.machine = machine;
        drivenMark = new DrivenMark(drivenMarkPath);
        this.open = open;
    }

    public string Id => BackendId;

    public ExperimentalOptions Options { get; }

    /// <summary>Its SMBIOS manufacturer is "Framework" on every model so far.</summary>
    private bool IsFramework => machine.Manufacturer.StartsWith("Framework", StringComparison.OrdinalIgnoreCase);

    public BackendProbe Probe() => IsFramework
        ? FirmwareProbe.Run(BackendId, $"Framework {machine.Product}", isTested: false, Options, open)
        : BackendProbe.Unsupported("This machine is not a Framework laptop.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsFramework || open() is not { } controller)
            throw new InvalidOperationException("This machine has no Framework embedded controller to open: is Framework's CrosEC driver installed?");

        try
        {
            return Task.FromResult<IHardwareSession>(new FrameworkSession(controller, machine.Product, drivenMark));
        }
        catch
        {
            controller.Dispose();
            throw;
        }
    }
}
