using System.Runtime.InteropServices;
using System.Text;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed class Par2RecoveryService
{
    public static bool IsExecutableAvailable(string? executablePath) =>
        Par2ExecutableResolver.IsAvailable(executablePath);

    public async Task<Par2RecoveryResult> ProcessDirectoryAsync(
        string directory,
        IReadOnlyList<string> downloadedFiles,
        string executablePath,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken,
        int verifiedFileRetentionDays = 0)
    {
        if (verifiedFileRetentionDays is < 0 or > 3650)
        {
            throw new ArgumentOutOfRangeException(nameof(verifiedFileRetentionDays));
        }

        var parFiles = downloadedFiles
            .Where(path => string.Equals(Path.GetExtension(path), ".par2", StringComparison.OrdinalIgnoreCase))
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (parFiles.Length == 0)
        {
            return new Par2RecoveryResult("", false);
        }

        var indexFiles = parFiles
            .Where(path => !Par2RecoveryFileCleaner.IsRecoveryVolume(path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (indexFiles.Length == 0)
        {
            return new Par2RecoveryResult(
                "PAR2 recovery volumes were found without an index file; they were kept.",
                true);
        }

        var executable = Par2ExecutableResolver.Resolve(executablePath);
        if (executable is null)
        {
            return new Par2RecoveryResult(
                $"PAR2 index files were found, but the configured tool '{executablePath}' was not found. Recovery files were kept.",
                true);
        }

        var verifiedSets = 0;
        var failedSets = new List<string>();
        var cleanupWarnings = new List<string>();
        var retainedRecoveryFiles = new List<string>();

        foreach (var indexFile in indexFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(indexFile))
            {
                continue;
            }

            progress.Report(new DownloadProgress(
                97,
                $"Checking PAR2 set {Path.GetFileName(indexFile)}"));

            Par2ProcessRunner.Par2ProcessResult result;
            try
            {
                result = await Par2ProcessRunner.RunRepairAsync(executable, indexFile, directory, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception
                or COMException)
            {
                failedSets.Add($"{Path.GetFileName(indexFile)}: {exception.Message}");
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (result.ExitCode != 0)
            {
                var details = string.IsNullOrWhiteSpace(result.Details)
                    ? $"par2cmdline returned exit code {result.ExitCode}."
                    : $"par2cmdline returned exit code {result.ExitCode}: {result.Details}";
                failedSets.Add($"{Path.GetFileName(indexFile)}: {details}");
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            string? cleanupWarning;
            if (verifiedFileRetentionDays > 0)
            {
                var (recoveryFiles, identificationWarning) =
                    Par2RecoveryFileCleaner.GetRecoverySetFiles(directory, indexFile);
                cleanupWarning = identificationWarning;
                if (cleanupWarning is null)
                {
                    retainedRecoveryFiles.AddRange(recoveryFiles);
                }
            }
            else
            {
                cleanupWarning = Par2RecoveryFileCleaner.DeleteRecoverySetFiles(directory, indexFile);
            }

            if (cleanupWarning is not null)
            {
                cleanupWarnings.Add($"{Path.GetFileName(indexFile)}: {cleanupWarning}");
            }

            verifiedSets++;
        }

        if (verifiedSets == 0 && failedSets.Count == 0)
        {
            return new Par2RecoveryResult("No PAR2 sets remained to process.", false);
        }

        var summary = new StringBuilder();
        if (verifiedSets > 0)
        {
            summary.Append($"PAR2: {verifiedSets:N0} set(s) verified/repaired.");
        }

        if (failedSets.Count > 0)
        {
            if (summary.Length > 0)
            {
                summary.Append(' ');
            }

            summary.Append("Recovery files for failed sets were kept. ");
            summary.Append(string.Join(" ", failedSets));
        }

        if (cleanupWarnings.Count > 0)
        {
            if (summary.Length > 0)
            {
                summary.Append(' ');
            }

            summary.Append("Some PAR2 files could not be removed: ");
            summary.Append(string.Join(" ", cleanupWarnings));
        }
        else if (retainedRecoveryFiles.Count > 0)
        {
            if (summary.Length > 0)
            {
                summary.Append(' ');
            }

            summary.Append($"Recovery files retained for {verifiedFileRetentionDays:N0} day(s).");
        }
        else if (verifiedSets > 0)
        {
            summary.Append(" Recovery files removed.");
        }

        return new Par2RecoveryResult(
            summary.ToString(),
            failedSets.Count > 0 || cleanupWarnings.Count > 0,
            retainedRecoveryFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

}
