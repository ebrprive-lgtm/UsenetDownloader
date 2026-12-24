namespace UsenetDownloader.Models;

public sealed record DownloadHistoryItem(
    string Name,
    string SourcePath,
    string? TemporaryDirectory,
    string Status,
    double Progress,
    string ProgressText,
    string FailureDetails,
    string WarningsText,
    string[] OutputPaths,
    string[] LogEntries,
    Guid Id = default,
    string? ResumeDirectory = null,
    int RetryableSegmentCount = 0,
    string MetricsText = "");
