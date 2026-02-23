using FanControl.Core.Models;

namespace FanControl.App.Persistence;

public interface IFanControlPersister
{
    Task PersistAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<TemperatureSensor> sensors,
        IReadOnlyCollection<FanCurve> fanCurves,
        CancellationToken cancellationToken = default);
    Task<(IReadOnlyCollection<FanDevice> Fans, IReadOnlyCollection<FanCurve> FanCurves)> RehydrateAsync(
        IReadOnlyCollection<FanDevice> fans,
        IReadOnlyCollection<FanController> fanControllers,
        IReadOnlyCollection<TemperatureSensor> sensors,
        CancellationToken cancellationToken = default);
}
