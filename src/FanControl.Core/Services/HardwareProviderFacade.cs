using FanControl.Core.Abstractions;
using FanControl.Core.Models;

namespace FanControl.Core.Services;

public class HardwareProviderFacade : IHardwareProviderFacade, IDisposable
{
    private readonly IEnumerable<IHardwareProvider> _providers;

    public HardwareProviderFacade(IEnumerable<IHardwareProvider> providers)
    {
        _providers = providers;
    }

    public async Task<IReadOnlyCollection<FanDevice>> GetFansAsync()
    {
        var allFans = new List<FanDevice>();

        foreach (var provider in _providers)
        {
            try
            {
                var fans = await provider.GetFansAsync();
                allFans.AddRange(fans);
            }
            catch (Exception)
            {
                // Log error but continue with other providers
            }
        }

        return allFans;
    }

    public async Task<IReadOnlyCollection<FanController>> GetFanControllersAsync()
    {
        var allControllers = new List<FanController>();

        foreach (var provider in _providers)
        {
            try
            {
                var controllers = await provider.GetFanControllersAsync();
                allControllers.AddRange(controllers);
            }
            catch (Exception)
            {
                // Log error but continue with other providers
            }
        }

        return allControllers;
    }

    public async Task<IReadOnlyCollection<TemperatureSensor>> GetTemperatureSensorsAsync()
    {
        var allSensors = new List<TemperatureSensor>();

        foreach (var provider in _providers)
        {
            try
            {
                var sensors = await provider.GetTemperatureSensorsAsync();
                allSensors.AddRange(sensors);
            }
            catch (Exception)
            {
                // Log error but continue with other providers
            }
        }

        return allSensors;
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            if (provider is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
