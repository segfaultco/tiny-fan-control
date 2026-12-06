using FanControl.App.Hardware;
using FanControl.Core.Hardware;
using FanControl.Hardware.Lhm;
using FanControl.Hardware.Simulation;

namespace FanControl.Service;

public static class HardwareBackends
{
    /// <summary>
    /// Registers every hardware backend and the runtime that opens them. A backend's options come from the
    /// <c>FanControl:Backends:&lt;id&gt;</c> section, e.g. <c>FanControl:Backends:lhm:Gpu = false</c>.
    /// </summary>
    /// <remarks>
    /// With <c>FanControl:Backends:sim:Enabled = true</c>, a simulated machine with every kind of fan replaces the real
    /// backends, for development; see <see cref="IsSimulated"/>.
    /// </remarks>
    public static IServiceCollection AddHardwareBackends(this IServiceCollection services, IConfiguration configuration)
    {
        if (IsSimulated(configuration))
        {
            services.AddSingleton<IHardwareBackend>(SimulatedBackend.CreateShowcase());
        }
        else
        {
            var lhmOptions = configuration.GetSection($"FanControl:Backends:{LhmBackend.BackendId}").Get<LhmOptions>() ?? new LhmOptions();
            services.AddSingleton<IHardwareBackend>(new LhmBackend(lhmOptions));
        }

        services.AddSingleton<HardwareRuntime>();
        return services;
    }

    /// <summary>
    /// Whether the configuration asks for the simulated machine instead of the real hardware. It never is by default.
    /// </summary>
    public static bool IsSimulated(IConfiguration configuration) =>
        configuration.GetValue<bool>($"FanControl:Backends:{SimulatedBackend.BackendId}:Enabled");
}
