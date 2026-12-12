using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanControl.Update;

/// <summary>What a release.json says. Only <see cref="ManifestVerifier"/> reads one.</summary>
/// <param name="Packages">By .NET's name for the kind of PC that each is for, e.g. <c>win-x64</c>.</param>
public sealed record ReleaseManifest(Version Version, IReadOnlyDictionary<string, PackageEntry> Packages);

/// <param name="Size">In bytes.</param>
/// <param name="Sha256">In hexadecimal.</param>
public sealed record PackageEntry(Uri Url, long Size, string Sha256);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ReleaseManifest))]
internal sealed partial class ManifestJson : JsonSerializerContext;
