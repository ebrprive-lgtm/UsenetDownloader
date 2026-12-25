namespace UsenetDownloader.Models;

public sealed record Par2RecoveryResult(
    string Summary,
    bool HasWarnings,
    IReadOnlyList<string>? VerifiedRecoveryFiles = null);
