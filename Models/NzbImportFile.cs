namespace UsenetDownloader.Models;

public sealed record NzbImportFile(
    string Path,
    string DisplayName,
    string? TemporaryDirectory);
