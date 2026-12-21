using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;
using Microsoft.Extensions.Logging;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Lhm.Adlx;

/// <summary>
/// The Radeon GPUs whose fan AMD's ADLX tunes, matched with LibreHardwareMonitor's: on those, its own fan control
/// writes through Overdrive 5, which their driver ignores (<c>.issue/hw/amd-adlx.md</c>).
/// </summary>
/// <remarks>
/// When the user turns it off, a fan is only read, rather than offer a control that does nothing.
/// </remarks>
internal sealed class RadeonFans : IDisposable
{
    private readonly IAdlx? adlx;
    private readonly string whyNone;
    private readonly Func<IHardware, string?> pnpStringOf;
    private readonly List<RadeonFanDriver> drivers = [];

    /// <param name="adlx">ADLX, or <see langword="null"/> when there is none; <paramref name="whyNone"/> then says why.</param>
    /// <param name="drive">Whether the fans may be driven, which the user can turn off.</param>
    /// <param name="drivenMark">The file that remembers, across a crash, that a fan may be driven.</param>
    /// <param name="logger">Told about a fan that can't be handed back as it was.</param>
    /// <param name="pnpStringOf">Gives a GPU's Plug and Play id; tests pass their own.</param>
    public RadeonFans(IAdlx? adlx, string whyNone, bool drive, DrivenMark drivenMark, ILogger logger, Func<IHardware, string?>? pnpStringOf = null)
    {
        this.adlx = adlx;
        this.whyNone = whyNone;
        Drive = drive;
        DrivenMark = drivenMark;
        Logger = logger;
        this.pnpStringOf = pnpStringOf ?? (hardware => (hardware as GenericGpu)?.DeviceId);
    }

    /// <summary>Opens ADLX. Only when some GPU is a Radeon: it costs memory, and a machine without one has nothing to gain.</summary>
    /// <param name="drivenMarkPath">The driven mark's file; without one, the fans are only read.</param>
    /// <remarks>
    /// Before LibreHardwareMonitor opens the GPUs, and closed before it closes them: both reach the GPU through AMD's ADL
    /// in the same process, and ADLX starting or ending under LibreHardwareMonitor's ADL broke it on a tester's RX 9070 XT.
    /// </remarks>
    public static RadeonFans Open(string? drivenMarkPath, ILogger logger)
    {
        var why = "ADLX needs Windows.";
        var adlx = OperatingSystem.IsWindows() ? AdlxLibrary.TryOpen(out why) : null;
        return new RadeonFans(
            adlx,
            why,
            drivenMarkPath is not null,
            new DrivenMark(drivenMarkPath ?? string.Empty),
            logger);
    }

    /// <summary>Gets a value indicating whether the fans may be driven.</summary>
    public bool Drive { get; }

    public DrivenMark DrivenMark { get; }

    public ILogger Logger { get; }

    /// <summary>Finds ADLX's fan of a GPU LibreHardwareMonitor found.</summary>
    /// <returns>The fan, or <see langword="null"/> when ADLX can't tune it.</returns>
    public IRadeonFan? FanOf(IHardware gpu)
    {
        if (adlx is null || gpu.HardwareType != HardwareType.GpuAmd || pnpStringOf(gpu) is not { Length: > 0 } pnpString)
            return null;

        // As LibreHardwareMonitor matches ADL's id with Windows': one may carry more of the device's instance path.
        foreach (var fan in adlx.Fans)
        {
            if (fan.PnpString.Length > 0 &&
                (fan.PnpString.Contains(pnpString, StringComparison.OrdinalIgnoreCase) || pnpString.Contains(fan.PnpString, StringComparison.OrdinalIgnoreCase)))
            {
                return fan;
            }
        }

        return null;
    }

    /// <summary>Creates what drives <paramref name="fan"/>, which owes a hand-back if a run that crashed may have driven it.</summary>
    public RadeonFanDriver DriverOf(IRadeonFan fan)
    {
        var driver = new RadeonFanDriver(fan, this, owed: DrivenMark.IsSet);
        drivers.Add(driver);
        return driver;
    }

    /// <summary>Clears the driven mark once no fan is driven, nor owes a hand-back.</summary>
    internal void Settle()
    {
        foreach (var driver in drivers)
        {
            if (driver.IsDriven || driver.IsOwed)
                return;
        }

        DrivenMark.Clear();
    }

    public string Describe() =>
        adlx is null ? $"\n-- AMD ADLX\n{whyNone}\n"
        : $"\n-- AMD ADLX\n{adlx.Describe()}" + (Drive
            ? "Radeon fans that ADLX tunes are driven through it. Tested on one RX 9070 XT; TinyFanControl:Backends:lhm:Adlx set to false turns it off.\n"
            : "Radeon fans that ADLX tunes are only read here.\n");

    public void Dispose() => adlx?.Dispose();
}
