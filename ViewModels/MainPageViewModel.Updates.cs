using System.Text.Json;
using UsenetDownloader.Services;

namespace UsenetDownloader.ViewModels;

public partial class MainPageViewModel
{
    public async Task CheckForUpdatesAsync()
    {
        try
        {
            var update = await _releaseService.GetNewerReleaseAsync(CurrentVersion);
            if (update is not { } newerRelease)
            {
                return;
            }

            AvailableUpdate = newerRelease;
            UpdateLinkText = $"Install v{newerRelease.Version}";
            HasUpdate = true;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or InvalidDataException
            or JsonException)
        {
            if (string.IsNullOrWhiteSpace(MainStatus))
            {
                MainStatus = $"Could not check GitHub for updates: {exception.Message}";
            }
        }
    }

    public Task<GitHubRelease> GetLatestReleaseForUpdateAsync(CancellationToken cancellationToken = default) =>
        _releaseService.GetLatestReleaseAsync(cancellationToken);

    public Task<string> DownloadUpdateAsync(
        GitHubRelease release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        _releaseService.DownloadReleaseAsync(release, progress, cancellationToken);
}
