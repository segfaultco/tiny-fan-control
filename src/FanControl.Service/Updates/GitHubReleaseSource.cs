using System.Security.Cryptography;
using FanControl.Update;

namespace FanControl.Service.Updates;

/// <summary>The releases on GitHub, and the one package that was downloaded from there.</summary>
/// <param name="feedUrl">Where the latest release.json is, with its signature next to it.</param>
/// <param name="packagePath">Where the package is saved: a place where only administrators can write.</param>
internal sealed class GitHubReleaseSource(string feedUrl, string packagePath) : IReleaseSource
{
    /// <summary>GitHub redirects it to the release that is marked as the latest one, which prereleases and drafts never are.</summary>
    public const string LatestRelease = "https://github.com/manuelserradev/fan-control/releases/latest/download/release.json";

    /// <summary>Far more than a release.json or a signature needs, and it isn't trusted yet.</summary>
    internal const int MaxManifestLength = 64 * 1024;

    /// <summary>The package, held so that what was checked is what msiexec gets: meanwhile nobody can write, move or delete it.</summary>
    private FileStream? held;

    /// <summary>How long a download may stand still.</summary>
    internal TimeSpan StallPatience { get; init; } = TimeSpan.FromMinutes(1);

    internal Func<HttpMessageHandler> NewHandler { get; init; } = () => new SocketsHttpHandler();

    public async Task<SignedManifest> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var client = Connect();
        client.MaxResponseContentBufferSize = MaxManifestLength;

        return new SignedManifest(
            await client.GetByteArrayAsync(Secure(feedUrl), cancellationToken).ConfigureAwait(false),
            await client.GetByteArrayAsync(Secure(feedUrl + ".sig"), cancellationToken).ConfigureAwait(false));
    }

    public async Task<string> DownloadAsync(PackageEntry package, Action<int> progress, CancellationToken cancellationToken)
    {
        DeletePackage();
        Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!);
        try
        {
            await FetchAsync(package, progress, cancellationToken).ConfigureAwait(false);

            // Held first and checked then, so there is no moment between the two.
            held = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(held, cancellationToken).ConfigureAwait(false));
            if (held.Length != package.Size || !hash.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded update isn't what was released.");

            return packagePath;
        }
        catch
        {
            DeletePackage();
            throw;
        }
    }

    public void DeletePackage()
    {
        held?.Dispose();
        held = null;
        try
        {
            File.Delete(packagePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Something still reads it, or the folder isn't there yet. The next download replaces it.
        }
    }

    private async Task FetchAsync(PackageEntry package, Action<int> progress, CancellationToken cancellationToken)
    {
        using var client = Connect();
        using var response = await client
            .GetAsync(Secure(package.Url.OriginalString), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(packagePath, FileMode.Create, FileAccess.Write, FileShare.None);

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var buffer = new byte[64 * 1024];
        var (length, percent) = (0L, 0);
        while (true)
        {
            patience.CancelAfter(StallPatience);
            var read = await body.ReadAsync(buffer, patience.Token).ConfigureAwait(false);
            if (read == 0)
                return;

            length += read;
            if (length > package.Size)
                throw new InvalidDataException("The downloaded update is larger than what was released.");

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

            var newPercent = (int)(length * 100 / package.Size);
            if (newPercent != percent)
                progress(percent = newPercent);
        }
    }

    /// <summary>For one check or one download: in between, the service shouldn't pay for a connection.</summary>
    private HttpClient Connect() => new(NewHandler());

    /// <summary>Only https. Redirects stay so too: .NET doesn't follow one from https to http.</summary>
    private static Uri Secure(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : throw new InvalidDataException($"Updates only come over https, not from '{url}'.");
}
