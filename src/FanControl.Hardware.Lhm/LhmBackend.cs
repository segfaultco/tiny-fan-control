using FanControl.Core.Hardware;
using LibreHardwareMonitor.Hardware;

namespace FanControl.Hardware.Lhm;

/// <summary>
/// Desktop hardware through LibreHardwareMonitor: Super I/O fan headers, CPUs, GPUs and USB fan controllers.
/// </summary>
public sealed class LhmBackend : IHardwareBackend
{
    public const string BackendId = "lhm";

    private readonly Func<LhmSession> open;

    public LhmBackend()
        : this(new LhmOptions())
    {
    }

    public LhmBackend(LhmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        open = () => OpenComputer(options);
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

    private static LhmSession OpenComputer(LhmOptions options)
    {
        var computer = new Computer
        {
            IsMotherboardEnabled = options.Motherboard,
            IsCpuEnabled = options.Cpu,
            IsGpuEnabled = options.Gpu,
            IsControllerEnabled = options.Controller,
        };

        computer.Open();
        var nvidia = NvidiaPower.Find();
        return new LhmSession(computer.Hardware, computer.Close, () => nvidia.IsOff, TimeProvider.System);
    }
}
