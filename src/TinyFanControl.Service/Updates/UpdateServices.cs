using System.Reflection;
using System.Runtime.InteropServices;
using TinyFanControl.Persistence;
using TinyFanControl.Update;

namespace TinyFanControl.Service.Updates;

/// <summary>Whether this service updates itself, and from where.</summary>
internal static class UpdateServices
{
    /// <summary>
    /// The public keys that releases are signed with, the one in use and a spare; <see cref="ReleaseVerifier"/> has their
    /// format. The maintainer keeps the private halves, the spare's off GitHub.
    /// </summary>
    /// <remarks>
    /// Installed copies only update to what one of the keys they were built with has signed, so a release that drops a key
    /// is signed with the other, and brings a new spare.
    /// </remarks>
    internal static readonly string[] TrustedKeys =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEFZhqX6d18UO6SkFUQocOjUB0WG0yFNvEPXwAF5nopl5yEmmtj8A0qptFJdYw9wjySOGlaqB2NIqC+A2x+Ob3oA==",
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEzRSRV3D4+PsFCHL3zSEolrQ+11oDH7CHj4UKKuLDd/FNpp9KI6f/5B9rCbvvW4OffGRQGuwfBUZpH5c4LnSaeg==",
    ];

    /// <summary>
    /// Registers the updater. For rehearsing a release, <c>TinyFanControl:Updates:TrustedKey</c> adds a key, and
    /// <c>TinyFanControl:Updates:FeedUrl</c> is where its SHA256SUMS is, with the .sig and the MSI next to it.
    /// </summary>
    /// <remarks>
    /// Whoever sets those has SYSTEM install what they like, and only an administrator can: the configuration of an installed
    /// service comes from appsettings.json in Program Files, from the machine's environment variables and the service's own,
    /// and from its command line, which are in HKEY_LOCAL_MACHINE. The folder Windows starts it in is System32, and the
    /// arguments a service can be started with aren't its command line.
    /// </remarks>
    public static IServiceCollection AddUpdates(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection("TinyFanControl:Updates");
        string[] keys = settings["TrustedKey"] is { Length: > 0 } key ? [.. TrustedKeys, key] : TrustedKeys;

        services.AddSingleton(provider => new UpdateWorker(new UpdateEngine(
            new GitHubReleaseSource(settings["FeedUrl"] ?? GitHubReleaseSource.LatestRelease, DataFolder.PathOf(configuration, "update.msi")),
            new MsiexecInstaller(DataFolder.PathOf(configuration, "update.log")),
            new TrayApp(
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "App", "TinyFanControl.WinUI3.exe")),
                DataFolder.PathOf(configuration, "update-task.xml"),
                provider.GetRequiredService<ILogger<TrayApp>>()),
            new UpdateStateStore(DataFolder.PathOf(configuration, "update-state.json")),
            new ReleaseVerifier(keys),
            Installed(),
            TimeProvider.System)));
        services.AddHostedService(provider => provider.GetRequiredService<UpdateWorker>());
        return services;
    }

    private static InstalledProduct Installed()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version!;
        return new InstalledProduct(
            new Version(version.Major, version.Minor, version.Build),
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant());
    }
}
