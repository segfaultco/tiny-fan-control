namespace FanControl.Update;

/// <summary>Where releases come from.</summary>
public interface IReleaseSource
{
    /// <summary>Gets what the latest release says about itself, which nobody has checked yet.</summary>
    Task<SignedManifest> GetLatestAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Downloads a package and gets its path. It has the size and the hash it should have, and nobody can change it until
    /// <see cref="DeletePackage"/> or the end of the process.
    /// </summary>
    /// <param name="progress">Called with how much of it there is, in percent, as it changes.</param>
    Task<string> DownloadAsync(PackageEntry package, Action<int> progress, CancellationToken cancellationToken);

    /// <summary>Deletes the last package that was downloaded, also by an earlier process, if it is still there.</summary>
    void DeletePackage();
}

/// <param name="Json">The release.json, byte for byte as it was signed.</param>
/// <param name="Signature">The release.json.sig; see <see cref="ManifestVerifier"/>.</param>
public sealed record SignedManifest(byte[] Json, byte[] Signature);
