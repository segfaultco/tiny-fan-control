using System.Diagnostics.Metrics;
using TinyFanControl.Core.Diagnostics;

namespace TinyFanControl.Hardware.Tests;

/// <summary>Counts the hardware updates <see cref="TinyFanControlMetrics"/> records, by hardware id, until disposed.</summary>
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
        listener.EnableMeasurementEvents(TinyFanControlMetrics.HardwareUpdates);
    }

    public IReadOnlyDictionary<string, long> Updates => updates;

    public void Dispose() => listener.Dispose();
}
