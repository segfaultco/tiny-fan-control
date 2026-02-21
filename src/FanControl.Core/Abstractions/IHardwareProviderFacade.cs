using FanControl.Core.Models;

namespace FanControl.Core.Abstractions;

public interface IHardwareProviderFacade
{
    Task<IReadOnlyCollection<FanDevice>> GetFansAsync();
    Task<IReadOnlyCollection<FanController>> GetFanControllersAsync();
    Task<IReadOnlyCollection<TemperatureSensor>> GetTemperatureSensorsAsync();
}
