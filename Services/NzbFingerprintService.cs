using System.Security.Cryptography;

namespace UsenetDownloader.Services;

public static class NzbFingerprintService
{
    public static async Task<string> ComputeAsync(
        string nzbPath,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            nzbPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }
}
