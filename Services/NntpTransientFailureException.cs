namespace UsenetDownloader.Services;

internal sealed class NntpTransientFailureException(string message, Exception? innerException = null)
    : IOException(message, innerException);

internal sealed class NntpPermanentFailureException(string message)
    : IOException(message);
