using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace UsenetDownloader.Services;

public sealed record DiagnosticsDownload(
    string Status,
    double Progress,
    string ProgressText,
    string FailureDetails,
    string WarningsText,
    string MetricsText,
    IReadOnlyList<string> LogEntries);

public sealed record DiagnosticsExportSnapshot(
    string AppVersion,
    string OperatingSystem,
    string ProcessArchitecture,
    bool ServerConfigured,
    int ConnectionTestCount,
    int SuccessfulConnectionTestCount,
    bool SettingsValid,
    string SettingsValidationMessage,
    bool? ServerTestSucceeded,
    string ConnectionTestMessage,
    string ConnectionTestDetails,
    string SettingsStatus,
    IReadOnlyList<string> ApplicationLog,
    IReadOnlyList<DiagnosticsDownload> Downloads,
    [property: JsonIgnore] IReadOnlyList<string> SensitiveValues);

public sealed class DiagnosticsExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly Regex SensitiveAssignment = new(
        @"(?i)\b(password|passwd|username|user\s*name|authorization|token|secret)\b(\s*[:=]\s*)([^\s,;]+)",
        RegexOptions.CultureInvariant);
    private static readonly Regex NntpPassword = new(
        @"(?i)\b(AUTHINFO\s+PASS\s+)\S+",
        RegexOptions.CultureInvariant);
    private static readonly Regex UrlCredentials = new(
        @"(?i)(://)[^/\s:@]+:[^/\s@]+@",
        RegexOptions.CultureInvariant);
    private static readonly Regex WindowsPath = new(
        @"(?<![A-Za-z0-9])(?:[A-Za-z]:\\|\\\\[^\\\s]+\\[^\\\s]+)[^\r\n""<>|]*",
        RegexOptions.CultureInvariant);
    private static readonly Regex UnixPath = new(
        @"(?<![A-Za-z0-9])/(?:home|Users|tmp|var|mnt)/[^\r\n""<>|]*",
        RegexOptions.CultureInvariant);

    public async Task ExportAsync(
        string destinationPath,
        DiagnosticsExportSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(snapshot);

        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("Could not determine the diagnostics destination directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{fullPath}.tmp";
        try
        {
            await using (var fileStream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var entry = archive.CreateEntry("diagnostics.json", CompressionLevel.Optimal);
                await using var entryStream = entry.Open();
                var sanitizedSnapshot = Redact(snapshot);
                await JsonSerializer.SerializeAsync(
                    entryStream,
                    sanitizedSnapshot,
                    JsonOptions,
                    cancellationToken);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static DiagnosticsExportSnapshot Redact(DiagnosticsExportSnapshot snapshot)
    {
        var secrets = snapshot.SensitiveValues
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(value => value.Length)
            .ToArray();

        string Sanitize(string? value)
        {
            var sanitized = value ?? "";
            foreach (var secret in secrets)
            {
                sanitized = sanitized.Replace(secret, "[REDACTED]", StringComparison.OrdinalIgnoreCase);
            }

            sanitized = SensitiveAssignment.Replace(sanitized, "$1$2[REDACTED]");
            sanitized = NntpPassword.Replace(sanitized, "$1[REDACTED]");
            sanitized = UrlCredentials.Replace(sanitized, "$1[REDACTED]@");
            sanitized = WindowsPath.Replace(sanitized, "[PATH]");
            return UnixPath.Replace(sanitized, "[PATH]");
        }

        return snapshot with
        {
            AppVersion = Sanitize(snapshot.AppVersion),
            OperatingSystem = Sanitize(snapshot.OperatingSystem),
            ProcessArchitecture = Sanitize(snapshot.ProcessArchitecture),
            ConnectionTestMessage = Sanitize(snapshot.ConnectionTestMessage),
            ConnectionTestDetails = Sanitize(snapshot.ConnectionTestDetails),
            SettingsValidationMessage = Sanitize(snapshot.SettingsValidationMessage),
            SettingsStatus = Sanitize(snapshot.SettingsStatus),
            ApplicationLog = snapshot.ApplicationLog.Select(Sanitize).ToArray(),
            Downloads = snapshot.Downloads.Select(download => download with
            {
                Status = Sanitize(download.Status),
                ProgressText = Sanitize(download.ProgressText),
                FailureDetails = Sanitize(download.FailureDetails),
                WarningsText = Sanitize(download.WarningsText),
                MetricsText = Sanitize(download.MetricsText),
                LogEntries = download.LogEntries.Select(Sanitize).ToArray()
            }).ToArray(),
            SensitiveValues = []
        };
    }
}
