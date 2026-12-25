using System.Net;
using System.Security.Cryptography;
using System.Text;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class GitHubReleaseServiceTests
{
    [Fact]
    public async Task GetNewerReleaseAsync_ReturnsNewerVersionAndVerifiedExecutableMetadata()
    {
        using var client = CreateClient(CreateReleaseJson("v1.2.4"));
        var service = new GitHubReleaseService(client);

        var release = await service.GetNewerReleaseAsync(new Version(1, 2, 3));

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 2, 4), release.Version);
        Assert.Equal("https://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/v1.2.4", release.PageUrl.AbsoluteUri);
        Assert.Equal(
            "https://github.com/ebrprive-lgtm/UsenetDownloader/releases/download/v1.2.4/UsenetDownloader.exe",
            release.DownloadUrl.AbsoluteUri);
        Assert.Equal(64, release.Sha256.Length);
        Assert.Equal(42, release.AssetSize);
    }

    [Theory]
    [InlineData("v1.2.3")]
    [InlineData("v1.2.2")]
    public async Task GetNewerReleaseAsync_ReturnsNullWhenReleaseIsNotNewer(string tag)
    {
        using var client = CreateClient(CreateReleaseJson(tag));
        var service = new GitHubReleaseService(client);

        var release = await service.GetNewerReleaseAsync(new Version(1, 2, 3));

        Assert.Null(release);
    }

    [Fact]
    public async Task GetLatestReleaseAsync_ReturnsTheCurrentReleaseForForcedUpdate()
    {
        using var client = CreateClient(CreateReleaseJson("v1.2.3"));
        var service = new GitHubReleaseService(client);

        var release = await service.GetLatestReleaseAsync();

        Assert.Equal(new Version(1, 2, 3), release.Version);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    public async Task GetNewerReleaseAsync_RejectsInvalidVersionTag(string tag)
    {
        using var client = CreateClient(CreateReleaseJson(tag));
        var service = new GitHubReleaseService(client);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GetNewerReleaseAsync(new Version(1, 0)));
    }

    [Theory]
    [InlineData("http://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/v2.0")]
    [InlineData("https://github.com.evil.test/ebrprive-lgtm/UsenetDownloader/releases/tag/v2.0")]
    [InlineData("https://github.com/another-owner/UsenetDownloader/releases/tag/v2.0")]
    [InlineData("https://github.com/ebrprive-lgtm/UsenetDownloader/issues/2")]
    public async Task GetNewerReleaseAsync_RejectsNonReleaseOrUntrustedUrls(string url)
    {
        using var client = CreateClient(CreateReleaseJson("v2.0", url));
        var service = new GitHubReleaseService(client);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GetNewerReleaseAsync(new Version(1, 0)));
    }

    [Fact]
    public async Task GetLatestReleaseAsync_RejectsMissingExecutableDigest()
    {
        var json = CreateReleaseJson("v2.0").Replace(
            $"sha256:{new string('0', 64)}",
            "sha1:abcd",
            StringComparison.Ordinal);
        using var client = CreateClient(json);
        var service = new GitHubReleaseService(client);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetLatestReleaseAsync());
    }

    [Fact]
    public async Task DownloadReleaseAsync_WritesFileAndReportsProgressAfterDigestVerification()
    {
        var bytes = Encoding.UTF8.GetBytes("verified executable payload");
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var downloadUrl = CreateDownloadUrl("v1.2.4");
        using var client = new HttpClient(new DelegateResponseHandler(request =>
        {
            Assert.Equal(downloadUrl, request.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            };
        }));
        var updateRoot = CreateTemporaryDirectory();
        try
        {
            var service = new GitHubReleaseService(client, updateRoot);
            var release = CreateRelease("v1.2.4", bytes.Length, digest);
            var progressReports = new List<UpdateDownloadProgress>();

            var path = await service.DownloadReleaseAsync(
                release,
                new RecordingProgress<UpdateDownloadProgress>(progressReports.Add));

            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(bytes.Length, progressReports[^1].BytesDownloaded);
            Assert.Equal(bytes.Length, progressReports[^1].TotalBytes);
        }
        finally
        {
            Directory.Delete(updateRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadReleaseAsync_RejectsIncorrectDigestAndRemovesPartialFile()
    {
        var bytes = Encoding.UTF8.GetBytes("not the expected executable");
        using var client = new HttpClient(new DelegateResponseHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            }));
        var updateRoot = CreateTemporaryDirectory();
        try
        {
            var service = new GitHubReleaseService(client, updateRoot);
            var release = CreateRelease("v1.2.4", bytes.Length, new string('0', 64));

            await Assert.ThrowsAsync<InvalidDataException>(
                () => service.DownloadReleaseAsync(release));

            Assert.Empty(Directory.EnumerateFiles(updateRoot, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(updateRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadReleaseAsync_RejectsUntrustedAssetUrlBeforeRequest()
    {
        using var client = new HttpClient(new DelegateResponseHandler(_ =>
            throw new InvalidOperationException("An untrusted URL should never be requested.")));
        var updateRoot = Path.Combine(Path.GetTempPath(), $"UsenetDownloaderTests-{Guid.NewGuid():N}");
        var service = new GitHubReleaseService(client, updateRoot);
        var release = CreateRelease(
            "v1.2.4",
            1,
            new string('0', 64),
            new Uri("https://example.com/UsenetDownloader.exe"));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.DownloadReleaseAsync(release));
    }

    [Fact]
    public async Task GetNewerReleaseAsync_PropagatesHttpFailures()
    {
        using var client = CreateClient("{}", HttpStatusCode.ServiceUnavailable);
        var service = new GitHubReleaseService(client);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => service.GetNewerReleaseAsync(new Version(1, 0)));
    }

    private static GitHubRelease CreateRelease(
        string tag,
        long size,
        string digest,
        Uri? downloadUrl = null)
    {
        var versionText = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)
            ? tag[1..]
            : tag;
        return new GitHubRelease(
            Version.Parse(versionText),
            new Uri($"https://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/{tag}"),
            downloadUrl ?? CreateDownloadUrl(tag),
            size,
            digest);
    }

    private static Uri CreateDownloadUrl(string tag) =>
        new($"https://github.com/ebrprive-lgtm/UsenetDownloader/releases/download/{tag}/UsenetDownloader.exe");

    private static string CreateReleaseJson(
        string tag,
        string pageUrl = "https://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/v1.2.4") =>
        $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "{{pageUrl}}",
          "assets": [
            {
              "name": "UsenetDownloader.exe",
              "size": 42,
              "digest": "sha256:{{new string('0', 64)}}",
              "browser_download_url": "https://github.com/ebrprive-lgtm/UsenetDownloader/releases/download/{{tag}}/UsenetDownloader.exe"
            }
          ]
        }
        """;

    private static HttpClient CreateClient(
        string responseBody,
        HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(new DelegateResponseHandler(request =>
        {
            Assert.Equal(
                "https://api.github.com/repos/ebrprive-lgtm/UsenetDownloader/releases/latest",
                request.RequestUri?.AbsoluteUri);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }));

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"UsenetDownloaderTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class RecordingProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class DelegateResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> createResponse)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(createResponse(request));
        }
    }
}
