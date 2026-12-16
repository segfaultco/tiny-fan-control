using System.Security.Cryptography;
using TinyFanControl.Update;

namespace TinyFanControl.Service.Updates;

/// <summary>The releases on GitHub, and the one package that was downloaded from there.</summary>
/// <param name="feedUrl">Where the latest SHA256SUMS is, with its signature and the packages next to it.</param>
/// <param name="packagePath">Where the package is saved: a place where only administrators can write.</param>
internal sealed class GitHubReleaseSource(string feedUrl, string packagePath) : IReleaseSource
{
    /// <summary>GitHub redirects it to the release that is marked as the latest one, which prereleases and drafts never are.</summary>
    public const string LatestRelease = "https://github.com/manuelserradev/tiny-fan-control/releases/latest/download/SHA256SUMS";

    /// <summary>Far more than a SHA256SUMS or a signature needs, and it isn't trusted yet.</summary>
    internal const int MaxChecksumsLength = 64 * 1024;

    /// <summary>The package, held so that what was checked is what msiexec gets: meanwhile nobody can write, move or delete it.</summary>
    private FileStream? held;

    /// <summary>In bytes, and far more than a package needs: the disk shouldn't fill up with what isn't one.</summary>
    internal long MaxPackageLength { get; init; } = 1024 * 1024 * 1024;

    /// <summary>How long a download may stand still.</summary>
    internal TimeSpan StallPatience { get; init; } = TimeSpan.FromMinutes(1);

    internal Func<HttpMessageHandler> NewHandler { get; init; } = () => new SocketsHttpHandler();

    public async Task<SignedChecksums> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var client = Connect();
        client.MaxResponseContentBufferSize = MaxChecksumsLength;

        return new SignedChecksums(
            await client.GetByteArrayAsync(Secure(feedUrl), cancellationToken).ConfigureAwait(false),
            await client.GetByteArrayAsync(Secure(feedUrl + ".sig"), cancellationToken).ConfigureAwait(false));
    }

    public async Task<string> DownloadAsync(ReleasePackage package, Action<int> progress, CancellationToken cancellationToken)
    {
        DeletePackage();
        Directory.CreateDirectory(Path.GetDirectoryName(packagePath)!);
        try
        {
            await FetchAsync(package, progress, cancellationToken).ConfigureAwait(false);

            // Held first and checked then, so there is no moment between the two.
            held = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(held, cancellationToken).ConfigureAwait(false));
            if (!hash.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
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

    private async Task FetchAsync(ReleasePackage package, Action<int> progress, CancellationToken cancellationToken)
    {
        using var client = Connect();
        using var response = await client
            .GetAsync(new Uri(Secure(feedUrl), package.FileName), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(packagePath, FileMode.Create, FileAccess.Write, FileShare.None);

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var expected = response.Content.Headers.ContentLength;
        var buffer = new byte[64 * 1024];
        var (length, percent) = (0L, 0);
        while (true)
        {
            patience.CancelAfter(StallPatience);
            var read = await body.ReadAsync(buffer, patience.Token).ConfigureAwait(false);
            if (read == 0)
                return;

            length += read;
            if (length > MaxPackageLength)
                throw new InvalidDataException("The downloaded update is larger than any release.");

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

            if (expected is not { } total)
                continue;

            var newPercent = (int)(length * 100 / total);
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
