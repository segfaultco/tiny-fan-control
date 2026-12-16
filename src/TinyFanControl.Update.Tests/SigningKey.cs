using System.Security.Cryptography;
using System.Text;

namespace TinyFanControl.Update.Tests;

/// <summary>A throwaway key, and the SHA256SUMS files it signs.</summary>
internal sealed class SigningKey
{
    public const string Sha256 = "39d8cbd398495afdd6bf9308709e5cc0ca5b7d1d6972092b95fb094adfb190ca";

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>As the verifier takes it.</summary>
    public string Public => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    public SignedChecksums Sign(string checksums)
    {
        var bytes = Encoding.UTF8.GetBytes(checksums);
        return new SignedChecksums(bytes, key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    public SignedChecksums SignRelease(string version, string architecture = "x64") =>
        Sign($"{Sha256}  TinyFanControl-{version}-{architecture}.msi\n");
}
