using Xunit;

namespace TinyFanControl.Update.Tests;

public sealed class ReleaseVerifierTests
{
    private const string Sha256 = SigningKey.Sha256;

    private readonly SigningKey key = new();
    private readonly ReleaseVerifier verifier;

    public ReleaseVerifierTests() => verifier = new ReleaseVerifier([key.Public]);

    [Fact]
    public void ReadsARelease()
    {
        var package = Assert.Single(verifier.Verify(key.SignRelease("1.3.0")));

        Assert.Equal(new ReleasePackage(new Version(1, 3, 0), "x64", Sha256), package);
        Assert.Equal("TinyFanControl-1.3.0-x64.msi", package.FileName);
    }

    [Fact]
    public void RefusesAChangedByte()
    {
        var signed = key.SignRelease("1.3.0");

        for (var i = 0; i < signed.Checksums.Length; i++)
        {
            var checksums = signed.Checksums.ToArray();
            checksums[i] ^= 1;
            AssertNotSigned(verifier, signed with { Checksums = checksums });
        }
    }

    [Fact]
    public void RefusesAnUnknownKey() => AssertNotSigned(verifier, new SigningKey().SignRelease("1.3.0"));

    [Fact]
    public void RefusesEverythingWithoutAKey() => AssertNotSigned(new ReleaseVerifier([]), key.SignRelease("1.3.0"));

    [Fact]
    public void TakesAnyOfItsKeys()
    {
        var spare = new SigningKey();

        Assert.NotEmpty(new ReleaseVerifier([key.Public, spare.Public]).Verify(spare.SignRelease("1.3.0")));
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
    [InlineData("TinyFanControl-1.3.0-x64.msi")]
    [InlineData("39d8  TinyFanControl-1.3.0-x64.msi")]
    [InlineData($"{Sha256}  TinyFanControl-1.3-x64.msi")]
    [InlineData($"{Sha256}  TinyFanControl-1.3.0.0-x64.msi")]
    [InlineData($"{Sha256}  TinyFanControl-99999999999.3.0-x64.msi")]
    [InlineData($"{Sha256}  TinyFanControl-latest-x64.msi")]
    [InlineData($"{Sha256}  ../TinyFanControl-1.3.0-x64.msi")]
    public void RefusesWhatHasNoPackage(string checksums) =>
        Assert.Contains("no package", Assert.Throws<InvalidDataException>(() => verifier.Verify(key.Sign(checksums))).Message);

    /// <summary>So that a later release can list more than this version knows.</summary>
    [Fact]
    public void IgnoresOtherFiles() =>
        Assert.Equal(
            ["TinyFanControl-2.0.0-arm64.msi", "TinyFanControl-2.0.0-x64.msi"],
            verifier.Verify(key.Sign($"""
                {Sha256}  TinyFanControl-2.0.0-arm64.msi
                {Sha256}  TinyFanControl-2.0.0-portable.zip
                {Sha256}  TinyFanControl-2.0.0-x64.msi
                """.ReplaceLineEndings("\n"))).Select(package => package.FileName));

    private static void AssertNotSigned(ReleaseVerifier verifier, SignedChecksums signed) =>
        Assert.Contains("isn't signed", Assert.Throws<InvalidDataException>(() => verifier.Verify(signed)).Message);
}
