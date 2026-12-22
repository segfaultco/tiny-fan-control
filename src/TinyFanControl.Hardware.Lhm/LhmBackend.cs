using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Lhm.Adlx;
using TinyFanControl.Hardware.Lhm.Direct;

namespace TinyFanControl.Hardware.Lhm;

/// <summary>
/// Desktop hardware through LibreHardwareMonitor: Super I/O fan headers, CPUs, GPUs and USB fan controllers.
/// </summary>
public sealed class LhmBackend : IHardwareBackend
{
    public const string BackendId = "lhm";

    private readonly Func<LhmSession> open;

    public LhmBackend()
        : this(new LhmOptions(), NullLogger.Instance)
    {
    }

    /// <param name="logger">Told about the hardware groups and chips left out because LibreHardwareMonitor failed on them.</param>
    /// <param name="drivenMarkPath">
    /// The file that remembers, across a crash, that a Radeon fan may be driven through ADLX; without one, none is.
    /// </param>
    public LhmBackend(LhmOptions options, ILogger logger, string? drivenMarkPath = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        Options = options;
        open = () => OpenComputer(options, logger, drivenMarkPath);
    }

    /// <param name="open">Opens the session; tests pass one over fake hardware.</param>
    internal LhmBackend(Func<LhmSession> open)
    {
        Options = new LhmOptions();
        this.open = open;
    }

    public string Id => BackendId;

    public LhmOptions Options { get; }

    public BackendProbe Probe() => OperatingSystem.IsWindows()
        ? BackendProbe.Supported("LibreHardwareMonitor reads this machine's sensors.")
        : BackendProbe.Unsupported("LibreHardwareMonitor needs Windows.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IHardwareSession>(open());
    }

    /// <summary>
    /// Opens each enabled group on its own, so that a group LibreHardwareMonitor fails on leaves out only its own
    /// hardware. A group that fails partway keeps what it opened before failing.
    /// </summary>
    internal static void OpenGroups(IEnumerable<(string Name, bool Enabled, Action Open)> groups, ILogger logger)
    {
        foreach (var (name, enabled, openGroup) in groups)
        {
            if (!enabled)
                continue;

            try
            {
                openGroup();
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "LibreHardwareMonitor could not open the {Group} hardware; the rest is used without it.", name);
            }
        }
    }

    /// <remarks>
    /// <see cref="Computer.Open"/> opens the enabled groups one after the other: one that throws stops it before the
    /// rest, and leaves those it opened open, since <see cref="Computer.Close"/> then does nothing. So the computer is
    /// opened with no group, and each group is turned on after, which opens it there and then.
    /// </remarks>
    private static LhmSession OpenComputer(LhmOptions options, ILogger logger, string? drivenMarkPath)
    {
        var gpuPower = GpuPower.Find();
        var radeonFans = options.Gpu && options.Adlx && gpuPower.Has(HardwareType.GpuAmd) ? RadeonFans.Open(drivenMarkPath, logger) : null;
        var computer = new Computer(new LhmSettings());
        computer.Open();

        try
        {
            // In Computer.Open's order: the Intel GPU group finds its GPUs through the CPU group.
            OpenGroups(
            [
                ("motherboard", options.Motherboard, () => computer.IsMotherboardEnabled = true),
                ("CPU", options.Cpu, () => computer.IsCpuEnabled = true),
                ("GPU", options.Gpu, () => computer.IsGpuEnabled = true),
                ("fan controller", options.Controller, () => computer.IsControllerEnabled = true),
            ], logger);

            return new LhmSession(computer.Hardware, computer.Close, gpuPower.IsOff, TimeProvider.System, logger, radeonFans, options.DirectReads ? DirectReaders.TryOpen : null);
        }
        catch
        {
            radeonFans?.Dispose();
            computer.Close();
            throw;
        }
    }
}
