using System.Text.Json;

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

            UpdateUri = newerRelease.Url;
            UpdateLinkText = $"Download v{newerRelease.Version.ToString(3)}";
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
}
