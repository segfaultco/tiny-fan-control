using System.Security.Cryptography;
using System.Text;

namespace FanControl.Update.Tests;

/// <summary>A throwaway key, and the release.json files it signs.</summary>
internal sealed class SigningKey
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>As the verifier takes it.</summary>
    public string Public => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    public SignedManifest Sign(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return new SignedManifest(bytes, key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    public SignedManifest SignRelease(string version, string rid = "win-x64") => Sign(ManifestOf(version, rid));

    public static string ManifestOf(string version, string rid = "win-x64") => $$"""
        {
          "version": "{{version}}",
          "packages": {
            "{{rid}}": { "url": "https://example.com/FanControl-{{version}}-x64.msi", "size": 1000, "sha256": "9f2c" }
          }
        }
        """;
}
