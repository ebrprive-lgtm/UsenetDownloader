using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed class Par2RecoveryService
{
    private static readonly byte[] PacketMagic = "PAR2\0PKT"u8.ToArray();
    private static readonly Regex RecoveryVolumeName = new(
        @"\.vol\d+\+\d+\.par2$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<Par2RecoveryResult> ProcessDirectoryAsync(
        string directory,
        IReadOnlyList<string> downloadedFiles,
        string executablePath,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken)
    {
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
            .Where(path => !RecoveryVolumeName.IsMatch(Path.GetFileName(path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (indexFiles.Length == 0)
        {
            return new Par2RecoveryResult(
                "PAR2 recovery volumes were found without an index file; they were kept.",
                true);
        }

        var executable = ResolveExecutable(executablePath);
        if (executable is null)
        {
            return new Par2RecoveryResult(
                $"PAR2 index files were found, but the configured tool '{executablePath}' was not found. Recovery files were kept.",
                true);
        }

        var verifiedSets = 0;
        var failedSets = new List<string>();
        var cleanupWarnings = new List<string>();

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

            Par2ProcessResult result;
            try
            {
                result = await RunRepairAsync(executable, indexFile, directory, cancellationToken);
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
            var cleanupWarning = DeleteRecoverySetFiles(directory, indexFile);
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
        else if (verifiedSets > 0)
        {
            summary.Append(" Recovery files removed.");
        }

        return new Par2RecoveryResult(summary.ToString(), failedSets.Count > 0 || cleanupWarnings.Count > 0);
    }

    public static bool IsExecutableAvailable(string? executablePath)
    {
        try
        {
            return ResolveExecutable(executablePath) is not null;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    private static string? ResolveExecutable(string? executablePath)
    {
        var configuredPath = executablePath?.Trim() ?? "";
        if (configuredPath.Length == 0)
        {
            return null;
        }

        if (Path.IsPathRooted(configuredPath)
            || configuredPath.Contains(Path.DirectorySeparatorChar)
            || configuredPath.Contains(Path.AltDirectorySeparatorChar))
        {
            var path = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(AppContext.BaseDirectory, configuredPath);
            return File.Exists(path) ? Path.GetFullPath(path) : null;
        }

        var appLocalPath = Path.Combine(AppContext.BaseDirectory, configuredPath);
        if (File.Exists(appLocalPath))
        {
            return appLocalPath;
        }

        var workingDirectoryPath = Path.Combine(Environment.CurrentDirectory, configuredPath);
        if (File.Exists(workingDirectoryPath))
        {
            return Path.GetFullPath(workingDirectoryPath);
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(searchPath))
        {
            return null;
        }

        foreach (var directory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmedDirectory = directory.Trim().Trim('"');
            if (trimmedDirectory.Length == 0)
            {
                continue;
            }

            var candidate = Path.Combine(trimmedDirectory, configuredPath);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static async Task<Par2ProcessResult> RunRepairAsync(
        string executable,
        string indexFile,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("r");
        startInfo.ArgumentList.Add(Path.GetFullPath(indexFile));

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("Could not start the configured PAR2 executable.");
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
            }

            await process.WaitForExitAsync();
            await Task.WhenAll(standardOutputTask, standardErrorTask);
            throw;
        }

        var output = await standardOutputTask;
        var error = await standardErrorTask;
        return new Par2ProcessResult(process.ExitCode, FormatOutput(error, output));
    }

    private static string FormatOutput(string standardError, string standardOutput)
    {
        var details = string.Join(
            Environment.NewLine,
            new[] { standardError.Trim(), standardOutput.Trim() }
                .Where(text => text.Length > 0));
        const int maximumDetailsLength = 2000;
        return details.Length <= maximumDetailsLength
            ? details
            : details[^maximumDetailsLength..];
    }

    private static string? DeleteRecoverySetFiles(string directory, string indexFile)
    {
        byte[]? setId;
        try
        {
            setId = ReadSetId(indexFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"repair succeeded, but the PAR2 set could not be identified for safe cleanup: {exception.Message}";
        }

        if (setId is null)
        {
            return "repair succeeded, but the PAR2 set could not be identified for safe cleanup; files were kept.";
        }

        var filesToDelete = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.par2", SearchOption.TopDirectoryOnly))
            {
                var candidateSetId = ReadSetId(path);
                if (candidateSetId is not null && candidateSetId.AsSpan().SequenceEqual(setId))
                {
                    filesToDelete.Add(path);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"repair succeeded, but recovery files could not be safely enumerated: {exception.Message}";
        }

        if (!filesToDelete.Contains(indexFile, StringComparer.OrdinalIgnoreCase))
        {
            return "repair succeeded, but the index file was not included in the matching PAR2 set; files were kept.";
        }

        var failures = new List<string>();
        foreach (var path in filesToDelete)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(path)} ({exception.Message})");
            }
        }

        return failures.Count == 0
            ? null
            : string.Join(", ", failures);
    }

    private static byte[]? ReadSetId(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            PacketMagic.Length + 40,
            FileOptions.SequentialScan);
        Span<byte> header = stackalloc byte[48];
        var bytesRead = 0;
        while (bytesRead < header.Length)
        {
            var read = stream.Read(header[bytesRead..]);
            if (read == 0)
            {
                return null;
            }

            bytesRead += read;
        }

        if (!header[..PacketMagic.Length].SequenceEqual(PacketMagic))
        {
            return null;
        }

        var packetLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(8, 8));
        if (packetLength < 64 || packetLength > (ulong)stream.Length)
        {
            return null;
        }

        return header.Slice(32, 16).ToArray();
    }

    private sealed record Par2ProcessResult(int ExitCode, string Details);
}
