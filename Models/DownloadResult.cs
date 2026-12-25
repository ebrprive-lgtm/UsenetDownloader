namespace UsenetDownloader.Models;

public sealed record DownloadResult(
    string Summary,
    bool HasWarnings,
    IReadOnlyList<string> OutputPaths,
    string WarningsText,
    int MissingSegmentCount = 0,
    long CompletedDataBytes = 0,
    double ElapsedSeconds = 0,
    long TransferredBytes = 0);
