using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TinyFanControl.Update;

/// <summary>Reads a release's SHA256SUMS, but only one that the maintainer signed: whoever signs it decides what SYSTEM installs.</summary>
/// <remarks>
/// <para>SHA256SUMS is what <c>sha256sum *.msi</c> prints. The names of the files say the version, so that is signed too.</para>
/// <para>
/// The SHA256SUMS.sig next to it is the raw output of <c>openssl dgst -sha256 -sign key.pem SHA256SUMS</c>: an ECDSA P-256
/// signature of the file's bytes, in DER. In .NET that is <c>SignData</c> with <c>DSASignatureFormat.Rfc3279DerSequence</c>.
/// </para>
/// </remarks>
/// <param name="trustedKeys">
/// The public keys, any of which is enough, as the base64 of their SubjectPublicKeyInfo: a PEM file without its first and
/// last line.
/// </param>
public sealed partial class ReleaseVerifier(IReadOnlyList<string> trustedKeys)
{
    /// <summary>Gets the release's MSIs. Lines about anything else are ignored, so that a later release can list more.</summary>
    /// <exception cref="InvalidDataException">Thrown when it isn't signed, or lists no MSI.</exception>
    public IReadOnlyList<ReleasePackage> Verify(SignedChecksums signed)
    {
        ArgumentNullException.ThrowIfNull(signed);

        // Before anything reads a byte of it.
        if (!trustedKeys.Any(key => HasSigned(key, signed)))
            throw new InvalidDataException("The release isn't signed by a key that TinyFanControl trusts.");

        ReleasePackage[] packages =
        [
            .. PackageLine().Matches(Encoding.UTF8.GetString(signed.Checksums)).Select(line => new ReleasePackage(
                Version.Parse(line.Groups["version"].Value),
                line.Groups["architecture"].Value,
                line.Groups["sha256"].Value)),
        ];
        return packages.Length > 0 ? packages : throw new InvalidDataException("The release has no package.");
    }

    private static bool HasSigned(string key, SignedChecksums signed)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        return ecdsa.VerifyData(signed.Checksums, signed.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    [GeneratedRegex(
        @"^(?<sha256>[0-9a-f]{64})  TinyFanControl-(?<version>[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})-(?<architecture>[a-z0-9]+)\.msi$",
        RegexOptions.Multiline)]
    private static partial Regex PackageLine();
}
