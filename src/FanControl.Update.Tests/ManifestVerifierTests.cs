using Xunit;

namespace FanControl.Update.Tests;

public sealed class ManifestVerifierTests
{
    private readonly SigningKey key = new();
    private readonly ManifestVerifier verifier;

    public ManifestVerifierTests() => verifier = new ManifestVerifier([key.Public]);

    [Fact]
    public void ReadsARelease()
    {
        var release = verifier.Verify(key.SignRelease("1.3.0"));

        Assert.Equal(new Version(1, 3, 0), release.Version);
        var (rid, package) = Assert.Single(release.Packages);
        Assert.Equal("win-x64", rid);
        Assert.Equal(new PackageEntry(new Uri("https://example.com/FanControl-1.3.0-x64.msi"), 1000, "9f2c"), package);
    }

    [Fact]
    public void RefusesAChangedByte()
    {
        var signed = key.SignRelease("1.3.0");

        for (var i = 0; i < signed.Json.Length; i++)
        {
            var json = signed.Json.ToArray();
            json[i] ^= 1;
            AssertNotSigned(verifier, signed with { Json = json });
        }
    }

    [Fact]
    public void RefusesAnUnknownKey() => AssertNotSigned(verifier, new SigningKey().SignRelease("1.3.0"));

    [Fact]
    public void RefusesEverythingWithoutAKey() => AssertNotSigned(new ManifestVerifier([]), key.SignRelease("1.3.0"));

    [Fact]
    public void TakesAnyOfItsKeys()
    {
        var spare = new SigningKey();

        Assert.NotNull(new ManifestVerifier([key.Public, spare.Public]).Verify(spare.SignRelease("1.3.0")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(5000)]
    public void RefusesWhatIsNoSignature(int length) =>
        AssertNotSigned(verifier, key.SignRelease("1.3.0") with { Signature = Enumerable.Repeat((byte)0x30, length).ToArray() });

    /// <summary>A signature of something else, as when the file was replaced while it was downloaded.</summary>
    [Fact]
    public void RefusesTheSignatureOfAnotherRelease() =>
        AssertNotSigned(verifier, key.SignRelease("1.3.0") with { Signature = key.SignRelease("1.3.1").Signature });

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "version": "1.3.0" }""")]
    [InlineData("""{ "version": "1.3.0", "packages": null }""")]
    [InlineData("""{ "version": "1.3", "packages": {} }""")]
    [InlineData("""{ "version": "1.3.0.0", "packages": {} }""")]
    [InlineData("""{ "version": "latest", "packages": {} }""")]
    public void RefusesWhatIsNoRelease(string json) =>
        Assert.Throws<InvalidDataException>(() => verifier.Verify(key.Sign(json)));

    /// <summary>So that a later release can say more than this version knows.</summary>
    [Fact]
    public void IgnoresWhatItDoesNotKnow() =>
        Assert.Equal(new Version(2, 0, 0), verifier.Verify(key.Sign("""{ "notes": ["x"], "version": "2.0.0", "packages": {} }""")).Version);

    private static void AssertNotSigned(ManifestVerifier verifier, SignedManifest signed) =>
        Assert.Contains("isn't signed", Assert.Throws<InvalidDataException>(() => verifier.Verify(signed)).Message);
}
