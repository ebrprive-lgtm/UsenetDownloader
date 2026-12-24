using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public interface ISettingsStore
{
    Task<(ServerSettings Settings, string Password, string ArchivePasswords)> LoadAsync(
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        ServerSettings settings,
        string password,
        string archivePasswords,
        CancellationToken cancellationToken = default);
}
