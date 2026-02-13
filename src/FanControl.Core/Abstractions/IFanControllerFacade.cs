using FanControl.Core.Models;

namespace FanControl.Core.Abstractions;

public interface IFanControllerFacade
{
    Task<IReadOnlyCollection<FanDevice>> GetAvailableFansAsync();
    Task<IReadOnlyCollection<TemperatureSensor>> GetTemperatureSensorsAsync();
}
