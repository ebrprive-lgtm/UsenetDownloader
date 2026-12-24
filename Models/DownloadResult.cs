namespace UsenetDownloader.Models;

public sealed record DownloadResult(
    string Summary,
    bool HasWarnings,
    IReadOnlyList<string> OutputPaths,
    string WarningsText,
    int MissingSegmentCount = 0);
