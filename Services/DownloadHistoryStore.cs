using System.Text.Json;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed class DownloadHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _historyPath;

    public DownloadHistoryStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UsenetDownloader",
            "downloads.json"))
    {
    }

    internal DownloadHistoryStore(string historyPath)
    {
        _historyPath = Path.GetFullPath(historyPath);
    }

    public async Task<IReadOnlyList<DownloadHistoryItem>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_historyPath))
        {
            return Array.Empty<DownloadHistoryItem>();
        }

        var json = await File.ReadAllTextAsync(_historyPath, cancellationToken);
        return JsonSerializer.Deserialize<DownloadHistoryItem[]>(json, JsonOptions)
            ?? throw new InvalidDataException("The saved download history is empty or invalid.");
    }

    public void Save(IReadOnlyList<DownloadHistoryItem> downloads)
    {
        var directory = Path.GetDirectoryName(_historyPath)
            ?? throw new InvalidOperationException("Could not determine the download history directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{_historyPath}.tmp";
        var json = JsonSerializer.Serialize(downloads, JsonOptions);
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, _historyPath, overwrite: true);
    }
}
