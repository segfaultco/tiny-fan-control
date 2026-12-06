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
        : this(OpenComputer)
    {
    }

    /// <param name="open">Opens the session; tests pass one over fake hardware.</param>
    internal LhmBackend(Func<LhmSession> open) => this.open = open;

    public string Id => BackendId;

    public BackendProbe Probe() => OperatingSystem.IsWindows()
        ? BackendProbe.Supported("LibreHardwareMonitor reads this machine's sensors.")
        : BackendProbe.Unsupported("LibreHardwareMonitor needs Windows.");

    public Task<IHardwareSession> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IHardwareSession>(open());
    }

    private static LhmSession OpenComputer()
    {
        var computer = new Computer
        {
            IsMotherboardEnabled = true,
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = false,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsControllerEnabled = true,
            IsBatteryEnabled = false,
            IsPsuEnabled = false,
        };

        computer.Open();
        return new LhmSession(computer.Hardware, computer.Close);
    }
}
