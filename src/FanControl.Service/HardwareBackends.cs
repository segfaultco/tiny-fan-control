using FanControl.App.Hardware;
using FanControl.Core.Hardware;
using FanControl.Hardware.Asus;
using FanControl.Hardware.Dell;
using FanControl.Hardware.Ec.Discovery;
using FanControl.Hardware.Ec;
using FanControl.Hardware.Framework;
using FanControl.Hardware.Lenovo;
using FanControl.Hardware.Lhm;
using FanControl.Hardware.Platform;
using FanControl.Hardware.Simulation;

namespace FanControl.Service;

public static class HardwareBackends
{
    /// <summary>The embedded controller control the user opted into for this machine, in the data folder: a profile id, never registers.</summary>
    public const string EcProfileFile = "ec-profile.json";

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
            services.AddSingleton<IHardwareBackend>(provider => new LhmBackend(
                OptionsOf<LhmOptions>(configuration, LhmBackend.BackendId),
                provider.GetRequiredService<ILogger<LhmBackend>>()));
            services.AddSingleton<IHardwareBackend>(new LegionGoBackend(
                OptionsOf<ExperimentalOptions>(configuration, LegionGoBackend.BackendId),
                DrivenMarkPath(configuration, LegionGoBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new AllyBackend(
                OptionsOf<ExperimentalOptions>(configuration, AllyBackend.BackendId),
                DrivenMarkPath(configuration, AllyBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new DellBackend(
                OptionsOf<ExperimentalOptions>(configuration, DellBackend.BackendId),
                DrivenMarkPath(configuration, DellBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new FrameworkBackend(
                OptionsOf<ExperimentalOptions>(configuration, FrameworkBackend.BackendId),
                DrivenMarkPath(configuration, FrameworkBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new EcBackend(
                OptionsOf<ExperimentalOptions>(configuration, EcBackend.BackendId),
                DrivenMarkPath(configuration, EcBackend.BackendId),
                DataFolder.PathOf(configuration, EcProfileFile)));

            // Offers a validated control to test and opt into; elsewhere it only reports firmware evidence. The simulated machine has no EC.
            services.AddSingleton<IFanDiscovery>(new EcDiscovery(DataFolder.PathOf(configuration, EcProfileFile)));
        }

        services.AddSingleton<HardwareRuntime>();
        return services;
    }

    /// <summary>
    /// Hands the fan back to its firmware if the service stopped in the middle of a discovery test, before anything opens
    /// the embedded controller. Never throws; the simulated machine has nothing to hand back.
    /// </summary>
    /// <returns>What was done, or <see langword="null"/> when no test was cut short.</returns>
    public static EcHandBack? HandBackAfterCrashedTest(IConfiguration configuration) => IsSimulated(configuration)
        ? null
        : EcRecovery.HandBackAfterCrash(DataFolder.PathOf(configuration, EcProfileFile));

    /// <summary>
    /// Whether the configuration asks for the simulated machine instead of the real hardware. It never is by default.
    /// </summary>
    public static bool IsSimulated(IConfiguration configuration) =>
        configuration.GetValue<bool>($"FanControl:Backends:{SimulatedBackend.BackendId}:Enabled");

    private static T OptionsOf<T>(IConfiguration configuration, string backendId) where T : new() =>
        configuration.GetSection($"FanControl:Backends:{backendId}").Get<T>() ?? new T();

    private static string DrivenMarkPath(IConfiguration configuration, string backendId) =>
        DataFolder.PathOf(configuration, $"{backendId}.driven");
}
