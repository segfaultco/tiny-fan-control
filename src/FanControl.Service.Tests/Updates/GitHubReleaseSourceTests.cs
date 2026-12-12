using System.Net;
using System.Security.Cryptography;
using FanControl.Service.Updates;
using FanControl.Update;
using Xunit;

namespace FanControl.Service.Tests.Updates;

public sealed class GitHubReleaseSourceTests : IDisposable
{
    private const string Feed = "https://example.com/release.json";
    private static readonly Uri PackageUrl = new("https://example.com/FanControl.msi");

    private readonly string folder = Path.Combine(Path.GetTempPath(), "modern-fan-control-tests", Guid.NewGuid().ToString("N"));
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
    public async Task GetsTheManifestAndItsSignature()
    {
        server.Files[new Uri(Feed)] = new MemoryStream([1, 2, 3]);
        server.Files[new Uri(Feed + ".sig")] = new MemoryStream([4, 5]);

        var signed = await source.GetLatestAsync(Token);

        Assert.Equal([1, 2, 3], signed.Json);
        Assert.Equal([4, 5], signed.Signature);
        Assert.True(server.Closed);
    }

    [Fact]
    public async Task RefusesAManifestThatIsTooLong()
    {
        server.Files[new Uri(Feed)] = new MemoryStream(new byte[GitHubReleaseSource.MaxManifestLength + 1]);

        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetLatestAsync(Token));
    }

    [Theory]
    [InlineData("http://example.com/release.json")]
    [InlineData("file:///C:/release.json")]
    [InlineData("release.json")]
    public async Task RefusesWhatIsNotHttps(string url)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => SourceOf(url).GetLatestAsync(Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(Entry() with { Url = new Uri(url, UriKind.RelativeOrAbsolute) }));
        Assert.Empty(server.Requested);
    }

    [Fact]
    public async Task DownloadsAPackage()
    {
        var progress = new List<int>();

        var path = await source.DownloadAsync(Entry(), progress.Add, Token);

        Assert.Equal(PackagePath, path);
        Assert.Equal(package, await ReadAsync());
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.Distinct().Order(), progress);
    }

    /// <summary>From before it is checked until it is installed.</summary>
    [Fact]
    public async Task NobodyCanChangeAPackage()
    {
        await DownloadAsync(Entry());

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
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(Entry() with { Sha256 = new string('0', 64) }));
        Assert.False(File.Exists(PackagePath));
    }

    [Theory]
    [InlineData(-1)] // which also never saves more than there should be
    [InlineData(1)]
    public async Task DeletesAPackageWithAnotherSize(int difference)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadAsync(Entry() with { Size = package.Length + difference }));
        Assert.False(File.Exists(PackagePath));
    }

    [Fact]
    public async Task DeletesWhatItGotOfAPackageThatCanNotBeDownloaded()
    {
        server.Files[PackageUrl] = new StalledStream([1, 2, 3]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DownloadAsync(Entry()));
        Assert.False(File.Exists(PackagePath));

        server.Files.Clear();
        await Assert.ThrowsAsync<HttpRequestException>(() => DownloadAsync(Entry()));
        Assert.False(File.Exists(PackagePath));
    }

    [Fact]
    public async Task ReplacesAStalePackage()
    {
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(PackagePath, new byte[300_000], Token);

        await DownloadAsync(Entry());

        Assert.Equal(package, await ReadAsync());
    }

    private GitHubReleaseSource SourceOf(string feedUrl) =>
        new(feedUrl, PackagePath) { NewHandler = () => server, StallPatience = TimeSpan.FromMilliseconds(100) };

    private PackageEntry Entry() => new(PackageUrl, package.Length, Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant());

    private Task<string> DownloadAsync(PackageEntry entry) => source.DownloadAsync(entry, _ => { }, Token);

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
