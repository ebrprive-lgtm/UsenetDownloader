namespace UsenetDownloader.Services;

internal sealed class NntpArticleUnavailableException(string message)
    : IOException(message);
