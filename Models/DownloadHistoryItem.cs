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
    string MetricsText = "",
    string? SourceFingerprint = null,
    string[]? ExtractedDirectories = null,
    long CompletedDataBytes = 0,
    double CompletedElapsedSeconds = 0,
    long CompletedTransferBytes = 0,
    string ExtractionFailureDetails = "");
