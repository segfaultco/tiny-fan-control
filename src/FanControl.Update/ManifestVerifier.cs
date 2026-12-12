using System.Security.Cryptography;
using System.Text.Json;

namespace FanControl.Update;

/// <summary>Reads a release.json, but only one that the maintainer signed: whoever signs it decides what SYSTEM installs.</summary>
/// <remarks>
/// The release.json.sig next to it is the raw output of <c>openssl dgst -sha256 -sign key.pem release.json</c>: an ECDSA P-256
/// signature of the file's bytes, in DER. In .NET that is <c>SignData</c> with <c>DSASignatureFormat.Rfc3279DerSequence</c>.
/// </remarks>
/// <param name="trustedKeys">
/// The public keys, any of which is enough, as the base64 of their SubjectPublicKeyInfo: a PEM file without its first and
/// last line.
/// </param>
public sealed class ManifestVerifier(IReadOnlyList<string> trustedKeys)
{
    /// <exception cref="InvalidDataException">Thrown when it isn't signed, or isn't a release.</exception>
    public ReleaseManifest Verify(SignedManifest signed)
    {
        ArgumentNullException.ThrowIfNull(signed);

        // Before anything reads a byte of it.
        if (!trustedKeys.Any(key => HasSigned(key, signed)))
            throw new InvalidDataException("The release isn't signed by a key that Fan Control trusts.");

        try
        {
            var manifest = JsonSerializer.Deserialize(signed.Json, ManifestJson.Default.ReleaseManifest);

            // Three numbers, which is what Windows Installer compares. To .NET, 1.2 is older than 1.2.0.
            if (manifest is { Version: { Build: >= 0, Revision: < 0 } })
                return manifest;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The release can't be read.", exception);
        }

        throw new InvalidDataException("The release's version isn't three numbers.");
    }

    private static bool HasSigned(string key, SignedManifest signed)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        return ecdsa.VerifyData(signed.Json, signed.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }
}
