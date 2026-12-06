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
    /// <summary>Saves <paramref name="state"/>. Curves whose sensor is not in <paramref name="sensors"/> are left out.</summary>
    Task PersistAsync(
        FanControlState state,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores the saved choices onto the devices the hardware has now: pairings, curves, fan modes and the thermal
    /// profile. Whatever refers to a device that is gone is dropped, except the thermal profile: it is kept as saved,
    /// so a backend that is back offers it again, and the app selects it only while some backend offers it.
    /// </summary>
    Task<FanControlState> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<FanController> fanControllers,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default);
}
