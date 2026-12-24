using System.Net;
using System.Text;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class GitHubReleaseServiceTests
{
    [Fact]
    public async Task GetNewerReleaseAsync_ReturnsNewerVersionAndOfficialReleaseUrl()
    {
        using var client = CreateClient("""{"tag_name":"v1.2.4","html_url":"https://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/v1.2.4"}""");
        var service = new GitHubReleaseService(client);

        var release = await service.GetNewerReleaseAsync(new Version(1, 2, 3));

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 2, 4), release.Value.Version);
        Assert.Equal("https://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/v1.2.4", release.Value.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("v1.2.3")]
    [InlineData("v1.2.2")]
    public async Task GetNewerReleaseAsync_ReturnsNullWhenReleaseIsNotNewer(string tag)
    {
        using var client = CreateClient(
            $$"""{"tag_name":"{{tag}}","html_url":"https://github.com/ebrprive-lgtm/UsenetDownloader/releases/tag/{{tag}}"}""");
        var service = new GitHubReleaseService(client);

        var release = await service.GetNewerReleaseAsync(new Version(1, 2, 3));

        Assert.Null(release);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    public async Task GetNewerReleaseAsync_RejectsInvalidVersionTag(string tag)
    {
        using var client = CreateClient(
            $$"""{"tag_name":"{{tag}}","html_url":"https://github.com/ebrprive-lgtm/UsenetDownloader/releases/latest"}""");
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
        using var client = CreateClient($$"""{"tag_name":"v2.0","html_url":"{{url}}"}""");
        var service = new GitHubReleaseService(client);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GetNewerReleaseAsync(new Version(1, 0)));
    }

    [Fact]
    public async Task GetNewerReleaseAsync_PropagatesHttpFailures()
    {
        using var client = CreateClient("{}", HttpStatusCode.ServiceUnavailable);
        var service = new GitHubReleaseService(client);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => service.GetNewerReleaseAsync(new Version(1, 0)));
    }

    private static HttpClient CreateClient(string responseBody, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(new StaticResponseHandler(() => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
        }));

    private sealed class StaticResponseHandler(Func<HttpResponseMessage> createResponse) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(
                "https://api.github.com/repos/ebrprive-lgtm/UsenetDownloader/releases/latest",
                request.RequestUri?.AbsoluteUri);
            return Task.FromResult(createResponse());
        }
    }
}
