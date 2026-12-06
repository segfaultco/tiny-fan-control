using FanControl.Core.Models;

namespace FanControl.App.Control;

/// <summary>
/// Hands the curve to the firmware as a table and lets it run the fan. The table is uploaded when the fan is taken
/// over: on the first tick, after a release (a failure, a suspend) and when the curve changes, which makes a new plan.
/// Every other tick writes nothing.
/// </summary>
internal sealed class FirmwareCurveStrategy(FirmwareCurveController controller, FirmwareCurveTable table) : IFanControlStrategy
{
    public FanController Controller => controller;

    /// <summary>Gets the curve resampled onto the firmware's temperature steps: what the fan runs.</summary>
    public FirmwareCurveTable Table { get; } = table;

    /// <remarks>The firmware reads its own sensor, so the target is not used.</remarks>
    public async ValueTask ApplyAsync(float targetPercentage, CancellationToken cancellationToken)
    {
        // A controller only remembers a table while it is acquired.
        if (Table.Equals(controller.UploadedTable))
            return;

        await controller.AcquireAsync(cancellationToken).ConfigureAwait(false);
        await controller.UploadAsync(Table, cancellationToken).ConfigureAwait(false);
    }
}
