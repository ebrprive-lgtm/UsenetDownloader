using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsenetDownloader.Services;

public sealed class GitHubReleaseService
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/ebrprive-lgtm/UsenetDownloader/releases/latest";
    private readonly HttpClient _client;

    public GitHubReleaseService()
        : this(CreateClient())
    {
    }

    internal GitHubReleaseService(HttpClient client)
    {
        _client = client;
    }

    public async Task<(Version Version, Uri Url)?> GetNewerReleaseAsync(Version currentVersion)
    {
        using var response = await _client.GetAsync(
            LatestReleaseUrl,
            HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync();
        var release = await JsonSerializer.DeserializeAsync<LatestRelease>(stream)
            ?? throw new InvalidDataException("GitHub returned an empty latest-release response.");
        var tagName = release.TagName ?? "";
        var versionText = tagName.StartsWith("v", StringComparison.OrdinalIgnoreCase)
            ? tagName[1..]
            : tagName;
        if (!Version.TryParse(versionText, out var latestVersion))
        {
            throw new InvalidDataException($"GitHub returned an invalid release tag: {tagName}");
        }

        if (!Uri.TryCreate(release.HtmlUrl, UriKind.Absolute, out var releaseUrl)
            || !string.Equals(releaseUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(releaseUrl.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !releaseUrl.AbsolutePath.StartsWith(
                "/ebrprive-lgtm/UsenetDownloader/releases/",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("GitHub returned an invalid release URL.");
        }

        return latestVersion > currentVersion
            ? (latestVersion, releaseUrl)
            : null;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("UsenetDownloader", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private sealed class LatestRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; init; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; init; }
    }
}
