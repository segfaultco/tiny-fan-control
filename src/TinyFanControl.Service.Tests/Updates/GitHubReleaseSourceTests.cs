using System.Net;
using System.Security.Cryptography;
using TinyFanControl.Service.Updates;
using TinyFanControl.Update;
using Xunit;

namespace TinyFanControl.Service.Tests.Updates;

public sealed class GitHubReleaseSourceTests : IDisposable
{
    private const string Feed = "https://example.com/SHA256SUMS";
    private static readonly Uri PackageUrl = new("https://example.com/TinyFanControl-1.3.0-x64.msi");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeServer server = new();
    private readonly byte[] package = RandomNumberGenerator.GetBytes(200_000);
    private readonly GitHubReleaseSource source;

    public GitHubReleaseSourceTests()
    {
        source = SourceOf(Feed);
        server.Files[PackageUrl] = new MemoryStream(package);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PackagePath => Path.Combine(folder, "update.msi");

    public void Dispose()
    {
        source.DeletePackage();
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task GetsTheChecksumsAndTheirSignature()
    {
        server.Files[new Uri(Feed)] = new MemoryStream([1, 2, 3]);
        server.Files[new Uri(Feed + ".sig")] = new MemoryStream([4, 5]);

        var signed = await source.GetLatestAsync(Token);

        Assert.Equal([1, 2, 3], signed.Checksums);
        Assert.Equal([4, 5], signed.Signature);
        Assert.True(server.Closed);
    }

    [Fact]
    public async Task RefusesChecksumsThatAreTooLong()
    {
        server.Files[new Uri(Feed)] = new MemoryStream(new byte[GitHubReleaseSource.MaxChecksumsLength + 1]);

        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetLatestAsync(Token));
    }

    [Theory]
    [InlineData("http://example.com/SHA256SUMS")]
    [InlineData("file:///C:/SHA256SUMS")]
    [InlineData("SHA256SUMS")]
    public async Task RefusesWhatIsNotHttps(string url)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => SourceOf(url).GetLatestAsync(Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => SourceOf(url).DownloadAsync(Package(), _ => { }, Token));
        Assert.Empty(server.Requested);
    }

    [Fact]
    public async Task DownloadsAPackage()
    {
        var progress = new List<int>();

        var path = await source.DownloadAsync(Package(), progress.Add, Token);

        Assert.Equal(PackagePath, path);
        Assert.Equal(package, await ReadAsync());
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.Distinct().Order(), progress);
    }

    /// <summary>From before it is checked until it is installed.</summary>
    [Fact]
    public async Task NobodyCanChangeAPackage()
    {
        await DownloadAsync(Package());

        Assert.Throws<IOException>(() => File.WriteAllBytes(PackagePath, [0]));
        Assert.Throws<IOException>(() => File.Move(PackagePath, PackagePath + ".old"));
        Assert.Throws<IOException>(() => File.Delete(PackagePath));
        Assert.Throws<IOException>(() => Directory.Move(folder, folder + ".old"));
        Assert.Equal(package, await ReadAsync()); // as msiexec does

        source.DeletePackage();
        Assert.False(File.Exists(PackagePath));
    }

    [Fact]
    public async Task DeletesAPackageWithAnotherHash()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(Package() with { Sha256 = new string('0', 64) }));
        Assert.False(File.Exists(PackagePath));
    }

    [Fact]
    public async Task DeletesAPackageThatIsTooLong()
    {
        var limited = SourceOf(Feed, maxPackageLength: package.Length - 1);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => limited.DownloadAsync(Package(), _ => { }, Token));
        Assert.Contains("larger", exception.Message);
        Assert.False(File.Exists(PackagePath));
    }

    [Fact]
    public async Task DeletesWhatItGotOfAPackageThatCanNotBeDownloaded()
    {
        var impatient = SourceOf(Feed, stallPatience: TimeSpan.FromMilliseconds(100));
        server.Files[PackageUrl] = new StalledStream([1, 2, 3]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => impatient.DownloadAsync(Package(), _ => { }, Token));
        Assert.False(File.Exists(PackagePath));

        server.Files.Clear();
        await Assert.ThrowsAsync<HttpRequestException>(() => DownloadAsync(Package()));
        Assert.False(File.Exists(PackagePath));
    }

    [Fact]
    public async Task ReplacesAStalePackage()
    {
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(PackagePath, new byte[300_000], Token);

        await DownloadAsync(Package());

        Assert.Equal(package, await ReadAsync());
    }

    // Patient unless a test is about stalling: a busy machine can take longer than a short patience over any read.
    private GitHubReleaseSource SourceOf(string feedUrl, long maxPackageLength = 1_000_000, TimeSpan? stallPatience = null) => new(feedUrl, PackagePath)
    {
        NewHandler = () => server,
        StallPatience = stallPatience ?? TimeSpan.FromMinutes(1),
        MaxPackageLength = maxPackageLength,
    };

    private ReleasePackage Package() => new(new Version(1, 3, 0), "x64", Convert.ToHexStringLower(SHA256.HashData(package)));

    private Task<string> DownloadAsync(ReleasePackage release) => source.DownloadAsync(release, _ => { }, Token);

    private async Task<byte[]> ReadAsync()
    {
        await using var file = new FileStream(PackagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes, Token);
        return bytes;
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public Dictionary<Uri, Stream> Files { get; } = [];

        public List<Uri> Requested { get; } = [];

        public bool Closed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!);
            return Task.FromResult(Files.TryGetValue(request.RequestUri!, out var file)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(file) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        protected override void Dispose(bool disposing) => Closed = true;
    }

    /// <summary>A connection that brings a few bytes and then nothing, without ever closing.</summary>
    private sealed class StalledStream(byte[] start) : MemoryStream(start)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            return read;
        }
    }
}
