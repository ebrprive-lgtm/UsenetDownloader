using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsenetDownloader.Services;

public sealed record GitHubRelease(
    Version Version,
    Uri PageUrl,
    Uri DownloadUrl,
    long AssetSize,
    string Sha256);

public readonly record struct UpdateDownloadProgress(long BytesDownloaded, long TotalBytes);

public sealed class GitHubReleaseService
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/ebrprive-lgtm/UsenetDownloader/releases/latest";
    private const string ReleasePagePrefix =
        "https://github.com/ebrprive-lgtm/UsenetDownloader/releases/";
    private const string ReleaseDownloadPathPrefix =
        "/ebrprive-lgtm/UsenetDownloader/releases/download/";
    private const string ExecutableName = "UsenetDownloader.exe";
    private readonly HttpClient _client;
    private readonly string _updatesRoot;

    public GitHubReleaseService()
        : this(CreateClient(), UpdateStoragePath.GetUpdatesRoot())
    {
    }

    internal GitHubReleaseService(HttpClient client, string? updatesRoot = null)
    {
        _client = client;
        _updatesRoot = updatesRoot ?? UpdateStoragePath.GetUpdatesRoot();
    }

    public async Task<GitHubRelease?> GetNewerReleaseAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        var release = await GetLatestReleaseAsync(cancellationToken);
        return release.Version > currentVersion ? release : null;
    }

    public async Task<GitHubRelease> GetLatestReleaseAsync(
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        using var response = await _client.GetAsync(
            LatestReleaseUrl,
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var releaseResponse = await JsonSerializer.DeserializeAsync<LatestRelease>(stream, cancellationToken: timeout.Token)
            ?? throw new InvalidDataException("GitHub returned an empty latest-release response.");

        var tagName = releaseResponse.TagName ?? "";
        var versionText = tagName.StartsWith("v", StringComparison.OrdinalIgnoreCase)
            ? tagName[1..]
            : tagName;
        if (!Version.TryParse(versionText, out var version))
        {
            throw new InvalidDataException($"GitHub returned an invalid release tag: {tagName}");
        }

        if (!Uri.TryCreate(releaseResponse.HtmlUrl, UriKind.Absolute, out var pageUrl)
            || !string.Equals(pageUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(pageUrl.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !pageUrl.IsDefaultPort
            || !string.IsNullOrEmpty(pageUrl.UserInfo)
            || !pageUrl.AbsoluteUri.StartsWith(ReleasePagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("GitHub returned an invalid release URL.");
        }

        var matchingAssets = releaseResponse.Assets?
            .Where(item => string.Equals(item.Name, ExecutableName, StringComparison.Ordinal))
            .ToArray() ?? [];
        if (matchingAssets.Length != 1 || matchingAssets[0].Size <= 0)
        {
            throw new InvalidDataException($"The GitHub release does not contain a valid {ExecutableName} asset.");
        }

        var asset = matchingAssets[0];
        if (!Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var downloadUrl)
            || !string.Equals(downloadUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(downloadUrl.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !downloadUrl.IsDefaultPort
            || !string.IsNullOrEmpty(downloadUrl.UserInfo)
            || !string.Equals(
                downloadUrl.AbsolutePath,
                $"{ReleaseDownloadPathPrefix}{Uri.EscapeDataString(tagName)}/{ExecutableName}",
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("GitHub returned an invalid executable download URL.");
        }

        var digest = asset.Digest;
        if (digest is null
            || digest.Length != 71
            || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            || digest[7..].Any(character => !Uri.IsHexDigit(character)))
        {
            throw new InvalidDataException("GitHub did not provide a valid SHA-256 digest for the release executable.");
        }

        return new GitHubRelease(
            version,
            pageUrl,
            downloadUrl,
            asset.Size,
            digest[7..].ToLowerInvariant());
    }

    public async Task<string> DownloadReleaseAsync(
        GitHubRelease release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(release.Version);
        ArgumentNullException.ThrowIfNull(release.DownloadUrl);
        ArgumentNullException.ThrowIfNull(release.Sha256);
        ValidateDownloadUrl(release.DownloadUrl, release.Version);
        if (release.AssetSize <= 0 || release.Sha256.Length != 64
            || release.Sha256.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new InvalidDataException("The release executable metadata is invalid.");
        }

        var versionDirectory = Path.Combine(_updatesRoot, release.Version.ToString());
        var stagingDirectory = Path.Combine(versionDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        var temporaryPath = Path.Combine(stagingDirectory, $"{ExecutableName}.download");
        var executablePath = Path.Combine(stagingDirectory, ExecutableName);

        try
        {
            using var response = await _client.GetAsync(
                release.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            ValidateFinalDownloadUrl(response.RequestMessage?.RequestUri ?? release.DownloadUrl);

            if (response.Content.Headers.ContentLength is long contentLength
                && contentLength != release.AssetSize)
            {
                throw new InvalidDataException("The downloaded executable size does not match the GitHub release metadata.");
            }

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long bytesDownloaded = 0;
            progress?.Report(new UpdateDownloadProgress(0, release.AssetSize));
            var lastProgressReport = Stopwatch.GetTimestamp();

            while (true)
            {
                var bytesRead = await input.ReadAsync(buffer.AsMemory(), cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                bytesDownloaded += bytesRead;
                if (bytesDownloaded > release.AssetSize)
                {
                    throw new InvalidDataException("The downloaded executable is larger than the GitHub release metadata.");
                }

                hash.AppendData(buffer, 0, bytesRead);
                await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                var timestamp = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(lastProgressReport, timestamp) >= TimeSpan.FromMilliseconds(150))
                {
                    progress?.Report(new UpdateDownloadProgress(bytesDownloaded, release.AssetSize));
                    lastProgressReport = timestamp;
                }
            }

            await output.FlushAsync(cancellationToken);
            progress?.Report(new UpdateDownloadProgress(bytesDownloaded, release.AssetSize));
            if (bytesDownloaded != release.AssetSize)
            {
                throw new InvalidDataException("The downloaded executable is incomplete.");
            }

            var actualDigest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actualDigest),
                Convert.FromHexString(release.Sha256)))
            {
                throw new InvalidDataException("The downloaded executable failed its SHA-256 integrity check.");
            }

            await output.DisposeAsync();
            File.Move(temporaryPath, executablePath);
            return executablePath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            if (!File.Exists(executablePath) && Directory.Exists(stagingDirectory))
            {
                Directory.Delete(stagingDirectory);
                if (Directory.Exists(versionDirectory)
                    && !Directory.EnumerateFileSystemEntries(versionDirectory).Any())
                {
                    Directory.Delete(versionDirectory);
                }
            }
        }
    }

    private static void ValidateDownloadUrl(Uri uri, Version version)
    {
        var versionPath = $"{ReleaseDownloadPathPrefix}{version}/{ExecutableName}";
        var versionTagPath = $"{ReleaseDownloadPathPrefix}v{version}/{ExecutableName}";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (!string.Equals(uri.AbsolutePath, versionPath, StringComparison.Ordinal)
                && !string.Equals(uri.AbsolutePath, versionTagPath, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The release executable URL is not trusted.");
        }
    }

    private static void ValidateFinalDownloadUrl(Uri? uri)
    {
        if (uri is null
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                && !uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("The executable download redirected to an untrusted URL.");
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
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

        [JsonPropertyName("assets")]
        public List<ReleaseAsset>? Assets { get; init; }
    }

    private sealed class ReleaseAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("size")]
        public long Size { get; init; }

        [JsonPropertyName("digest")]
        public string? Digest { get; init; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; init; }
    }
}
