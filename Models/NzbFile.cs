namespace UsenetDownloader.Models;

public sealed record NzbSegment(int Number, string MessageId, long? EstimatedBytes = null);

public sealed record NzbFile(string Name, IReadOnlyList<NzbSegment> Segments);

public sealed record DownloadProgress(
    double Percentage,
    string Status,
    int? UnavailableArticleCount = null,
    string? UnavailableArticleDetails = null,
    long? TransferredBytes = null,
    long? RemainingBytesEstimate = null);
