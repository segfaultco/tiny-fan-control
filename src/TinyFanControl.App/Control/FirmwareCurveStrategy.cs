using TinyFanControl.Core.Models;

namespace TinyFanControl.App.Control;

/// <summary>
/// Hands the curve to the firmware as a table and lets it run the fan. The table is uploaded when the fan is taken
/// over: on the first tick, after a release (a failure, a suspend) and when the curve changes, which makes a new plan.
/// After that it is uploaded again every <see cref="RefreshInterval"/>; every other tick writes nothing.
/// </summary>
/// <remarks>
/// Firmware drops a table without saying so: when the thermal profile changes, from here, a hotkey or the vendor's own
/// app, or when the charger is plugged in. Until the next upload the fan runs on the firmware's own curve.
/// </remarks>
internal sealed class FirmwareCurveStrategy : IFanControlStrategy
{
    /// <summary>The longest the firmware runs its own curve after it dropped the table.</summary>
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    private readonly FirmwareCurveController controller;
    private readonly TimeProvider time;

    /// <summary>When the table was last uploaded, or this plan was made.</summary>
    private long uploadTimestamp;

    public FirmwareCurveStrategy(FirmwareCurveController controller, FirmwareCurveTable table, TimeProvider time)
    {
        this.controller = controller;
        this.time = time;
        Table = table;
        uploadTimestamp = time.GetTimestamp();
    }

    public FanController Controller => controller;

    /// <summary>Gets the curve resampled onto the firmware's temperature steps: what the fan runs.</summary>
    public FirmwareCurveTable Table { get; }

    /// <summary>Gets how long until the next upload. Until then nothing here has to run: the firmware follows its own sensor.</summary>
    /// <remarks>Like a curve's probe, it is due a little early, so that it shares a tick that runs anyway.</remarks>
    public TimeSpan TimeUntilDue
    {
        get
        {
            if (!Table.Equals(controller.UploadedTable))
                return TimeSpan.Zero;

            var elapsed = time.GetElapsedTime(uploadTimestamp);
            return elapsed >= RefreshInterval * FanCurve.DueFraction ? TimeSpan.Zero : RefreshInterval - elapsed;
        }
    }

    /// <remarks>The firmware reads its own sensor, so the target is not used.</remarks>
    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        // A controller only remembers a table while it is acquired.
        if (TimeUntilDue > TimeSpan.Zero)
            return;

        await controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await controller.UploadAsync(Table, cancellationToken).ConfigureAwait(false);
        uploadTimestamp = time.GetTimestamp();
    }
}
