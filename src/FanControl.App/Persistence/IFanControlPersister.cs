using FanControl.Core.Models;

namespace FanControl.App.Persistence;

/// <summary>
/// What the user chose, as it is saved and restored.
/// </summary>
/// <param name="Fans">The fans; each one's controller is its pairing.</param>
/// <param name="FanCurves">The curves, in order.</param>
/// <param name="AutoFanIds">The fans the user left to their firmware, even if a curve lists them.</param>
/// <param name="ThermalProfileId">The thermal profile the user selected last, or <see langword="null"/> for none.</param>
public sealed record FanControlState(
    IReadOnlyCollection<FanDevice> Fans,
    IReadOnlyCollection<FanCurve> FanCurves,
    IReadOnlyCollection<string> AutoFanIds,
    string? ThermalProfileId);

public interface IFanControlPersister
{
    /// <summary>Saves <paramref name="state"/>. Not safe to call twice at once; the app's operations take turns.</summary>
    Task PersistAsync(FanControlState state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores the saved choices onto the devices the hardware has now: pairings, curves, fan modes and the thermal
    /// profile. Choices for a device that isn't there now, e.g. because its backend failed, are left out but stay saved
    /// for when it is back. Fan modes and the thermal profile are restored all the same, and wait for it in the app.
    /// </summary>
    Task<FanControlState> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<FanController> fanControllers,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default);
}
