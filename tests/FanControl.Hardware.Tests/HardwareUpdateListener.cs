using System.Diagnostics.Metrics;
using FanControl.Core.Diagnostics;

namespace FanControl.Hardware.Tests;

/// <summary>Counts the hardware updates <see cref="FanControlMetrics"/> records, by hardware id, until disposed.</summary>
internal sealed class HardwareUpdateListener : IDisposable
{
    private readonly MeterListener listener = new();
    private readonly Dictionary<string, long> updates = [];

    public HardwareUpdateListener()
    {
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            var hardwareId = (string)tags.ToArray().Single(tag => tag.Key == "hardware.id").Value!;
            updates[hardwareId] = updates.GetValueOrDefault(hardwareId) + count;
        });
        listener.EnableMeasurementEvents(FanControlMetrics.HardwareUpdates);
    }

    public IReadOnlyDictionary<string, long> Updates => updates;

    public void Dispose() => listener.Dispose();
}
