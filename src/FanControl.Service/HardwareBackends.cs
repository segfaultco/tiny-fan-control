using FanControl.App.Hardware;
using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;

namespace FanControl.Service;

public static class HardwareBackends
{
    /// <summary>
    /// Registers every hardware backend and the runtime that opens them. A backend's options come from the
    /// <c>FanControl:Backends:&lt;id&gt;</c> section, e.g. <c>FanControl:Backends:lhm:Gpu = false</c>.
    /// </summary>
    public static IServiceCollection AddHardwareBackends(this IServiceCollection services, IConfiguration configuration)
    {
        var lhmOptions = configuration.GetSection($"FanControl:Backends:{LhmBackend.BackendId}").Get<LhmOptions>() ?? new LhmOptions();
        services.AddSingleton<IHardwareBackend>(new LhmBackend(lhmOptions));
        services.AddSingleton<HardwareRuntime>();
        return services;
    }
}
