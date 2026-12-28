using TinyFanControl.Core.Models;

namespace TinyFanControl.App;

/// <summary>
/// What the user chose, as it is saved and restored.
/// </summary>
/// <param name="FanCurves">The curves, in order.</param>
/// <param name="AutoFanIds">The fans the user left to their firmware, even if a curve lists them.</param>
/// <param name="ThermalProfileId">The thermal profile the user selected last, or <see langword="null"/> for none.</param>
public sealed record TinyFanControlState(
    IReadOnlyCollection<FanCurve> FanCurves,
    IReadOnlyCollection<string> AutoFanIds,
    string? ThermalProfileId)
{
    /// <summary>
    /// Most curves there can be. Every snapshot has them all, and a client refuses a snapshot that is too long.
    /// </summary>
    public const int MaxFanCurves = 64;
}

public interface IAppStateStore
{
    /// <summary>Saves <paramref name="state"/>. Not safe to call twice at once; the app's operations take turns.</summary>
    Task PersistAsync(TinyFanControlState state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores the saved choices onto the devices the hardware has now: curves, fan modes and the thermal
    /// profile. Choices for a device that isn't there now, e.g. because its backend failed, are left out but stay saved
    /// for when it is back. Fan modes and the thermal profile are restored all the same, and wait for it in the app.
    /// </summary>
    Task<TinyFanControlState> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default);
}
