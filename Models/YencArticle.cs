namespace UsenetDownloader.Models;

public sealed record YencArticle(
    byte[] Payload,
    YencArticleMetadata Metadata);

public sealed record YencArticleMetadata(
    long FileSize,
    int? PartNumber,
    int? TotalParts,
    long? PartBegin,
    long? PartEnd);
