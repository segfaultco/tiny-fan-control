using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Asus;
using TinyFanControl.Hardware.Dell;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Framework;
using TinyFanControl.Hardware.Lenovo;
using TinyFanControl.Hardware.Lhm;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Hardware.Simulation;

namespace TinyFanControl.Service;

public static class HardwareBackends
{
    /// <summary>The embedded controller control the user opted into for this machine, in the data folder: a profile id, never registers.</summary>
    public const string EcProfileFile = "ec-profile.json";

    /// <summary>
    /// Registers every hardware backend and the runtime that opens them. A backend's options come from the
    /// <c>TinyFanControl:Backends:&lt;id&gt;</c> section, e.g. <c>TinyFanControl:Backends:lhm:Gpu = false</c>.
    /// </summary>
    /// <remarks>
    /// With <c>TinyFanControl:Backends:sim:Enabled = true</c>, a simulated machine with every kind of fan replaces the real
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
                LhmOptionsOf(configuration),
                provider.GetRequiredService<ILogger<LhmBackend>>()));
            services.AddSingleton<IHardwareBackend>(new LegionGoBackend(
                ExperimentalOptionsOf(configuration, LegionGoBackend.BackendId),
                DrivenMarkPath(configuration, LegionGoBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new AllyBackend(
                ExperimentalOptionsOf(configuration, AllyBackend.BackendId),
                DrivenMarkPath(configuration, AllyBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new DellBackend(
                ExperimentalOptionsOf(configuration, DellBackend.BackendId),
                DrivenMarkPath(configuration, DellBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new FrameworkBackend(
                ExperimentalOptionsOf(configuration, FrameworkBackend.BackendId),
                DrivenMarkPath(configuration, FrameworkBackend.BackendId)));
            services.AddSingleton<IHardwareBackend>(new EcBackend(
                ExperimentalOptionsOf(configuration, EcBackend.BackendId),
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
        ReadBool(configuration, $"TinyFanControl:Backends:{SimulatedBackend.BackendId}:Enabled", defaultValue: false);

    private static LhmOptions LhmOptionsOf(IConfiguration configuration)
    {
        var section = configuration.GetSection($"TinyFanControl:Backends:{LhmBackend.BackendId}");
        return new LhmOptions
        {
            Motherboard = ReadBool(section, nameof(LhmOptions.Motherboard), defaultValue: true),
            Cpu = ReadBool(section, nameof(LhmOptions.Cpu), defaultValue: true),
            Gpu = ReadBool(section, nameof(LhmOptions.Gpu), defaultValue: true),
            Controller = ReadBool(section, nameof(LhmOptions.Controller), defaultValue: true),
        };
    }

    private static ExperimentalOptions ExperimentalOptionsOf(IConfiguration configuration, string backendId) => new()
    {
        Experimental = ReadBool(configuration, $"TinyFanControl:Backends:{backendId}:{nameof(ExperimentalOptions.Experimental)}", defaultValue: false),
    };

    private static bool ReadBool(IConfiguration configuration, string key, bool defaultValue) =>
        configuration[key] is { Length: > 0 } raw ? bool.Parse(raw) : defaultValue;

    private static string DrivenMarkPath(IConfiguration configuration, string backendId) =>
        DataFolder.PathOf(configuration, $"{backendId}.driven");
}
