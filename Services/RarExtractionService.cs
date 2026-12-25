using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using System.Text.RegularExpressions;

namespace UsenetDownloader.Services;

public sealed class RarExtractionService
{
    private static readonly Regex MultipartRarVolume = new(
        @"^(?<stem>.+)\.part(?<part>\d+)\.rar$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string ResolveFirstVolumePath(string archivePath)
    {
        var fullPath = Path.GetFullPath(archivePath);
        var match = MultipartRarVolume.Match(Path.GetFileName(fullPath));
        if (!match.Success)
        {
            return fullPath;
        }

        var partNumber = match.Groups["part"].Value;
        var normalizedPartNumber = partNumber.TrimStart('0');
        if (normalizedPartNumber.Length == 0 || normalizedPartNumber == "1")
        {
            return fullPath;
        }

        var firstPartNumber = $"{new string('0', partNumber.Length - 1)}1";
        var firstVolumeName = $"{match.Groups["stem"].Value}.part{firstPartNumber}.rar";
        return Path.Combine(Path.GetDirectoryName(fullPath)!, firstVolumeName);
    }

    public Task<(string? OutputDirectory, string? FailureReason)> TryExtractAsync(
        string archivePath,
        string outputFolderName,
        IReadOnlyList<string> passwords,
        CancellationToken cancellationToken = default,
        IProgress<string>? progress = null)
    {
        var fullArchivePath = Path.GetFullPath(archivePath);
        var safeOutputFolderName = Path.GetFileName(outputFolderName);
        if (string.IsNullOrWhiteSpace(safeOutputFolderName)
            || safeOutputFolderName is "." or "..")
        {
            throw new ArgumentException("An extraction folder name is required.", nameof(outputFolderName));
        }

        var passwordCandidates = passwords.Count == 0
            ? new string?[] { null }
            : passwords.Select(password => (string?)password).ToArray();

        return Task.Run(
            () => TryExtract(fullArchivePath, safeOutputFolderName, passwordCandidates, cancellationToken, progress),
            cancellationToken);
    }

    private static (string? OutputDirectory, string? FailureReason) TryExtract(
        string archivePath,
        string outputFolderName,
        IReadOnlyList<string?> passwords,
        CancellationToken cancellationToken,
        IProgress<string>? progress)
    {
        string? lastFailure = null;
        for (var passwordIndex = 0; passwordIndex < passwords.Count; passwordIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var firstVolumePath = ResolveFirstVolumePath(archivePath);
            if (!File.Exists(firstVolumePath))
            {
                var message = string.Equals(firstVolumePath, archivePath, StringComparison.OrdinalIgnoreCase)
                    ? $"The RAR archive '{Path.GetFileName(archivePath)}' could not be found."
                    : $"The first RAR volume '{Path.GetFileName(firstVolumePath)}' is missing. Download or select part 1 before extracting.";
                progress?.Report(message);
                return (null, message);
            }

            if (!string.Equals(firstVolumePath, archivePath, StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report($"Starting extraction from the first RAR volume: {Path.GetFileName(firstVolumePath)}.");
            }

            var password = passwords[passwordIndex];
            progress?.Report(password is null
                ? "Trying extraction without a password."
                : $"Trying archive password {passwordIndex + 1} of {passwords.Count}.");
            var temporaryDirectory = GetTemporaryDirectory(archivePath);
            try
            {
                Directory.CreateDirectory(temporaryDirectory);
                using var archive = RarArchive.OpenArchive(
                    firstVolumePath,
                    new ReaderOptions { Password = password ?? string.Empty });
                var extraction = ExtractEntries(archive, temporaryDirectory, cancellationToken, progress);
                if (extraction.ExtractedFileCount == 0)
                {
                    lastFailure = extraction.Warning ?? "The archive did not contain any extractable files.";
                    progress?.Report("No complete files could be extracted from the archive.");
                    return (null, lastFailure);
                }

                var outputDirectory = MoveToAvailableDirectory(
                    temporaryDirectory,
                    firstVolumePath,
                    outputFolderName);
                var successMessage = extraction.Warning is null
                    ? password is null
                        ? "Extraction succeeded without a password."
                        : $"Archive password attempt {passwordIndex + 1} succeeded."
                    : "Extraction completed with incomplete entries skipped.";
                progress?.Report(successMessage);
                return (outputDirectory, extraction.Warning);
            }
            catch (Exception exception) when (exception is IncompleteArchiveException or ArchiveOperationException)
            {
                lastFailure = exception is IncompleteArchiveException
                    ? $"The RAR archive is incomplete: {exception.Message}"
                    : $"The RAR archive could not be fully extracted: {exception.Message}";
                progress?.Report("The archive is incomplete or damaged; opening it with the default app may recover more files.");
                if (Directory.Exists(temporaryDirectory)
                    && Directory.EnumerateFiles(
                        temporaryDirectory,
                        "*",
                        SearchOption.AllDirectories).Any())
                {
                    var outputDirectory = MoveToAvailableDirectory(
                        temporaryDirectory,
                        firstVolumePath,
                        outputFolderName);
                    return (outputDirectory, lastFailure);
                }

                return (null, lastFailure);
            }
            catch (Exception exception) when (exception is SharpCompress.Common.CryptographicException
                or System.Security.Cryptography.CryptographicException
                or InvalidDataException
                or InvalidFormatException)
            {
                lastFailure = exception.Message;
                progress?.Report(password is null
                    ? "Extraction without a password failed."
                    : $"Archive password attempt {passwordIndex + 1} failed.");
            }
            finally
            {
                if (Directory.Exists(temporaryDirectory))
                {
                    Directory.Delete(temporaryDirectory, recursive: true);
                }
            }
        }

        return (null, lastFailure ?? "The archive could not be extracted.");
    }

    private static (int ExtractedFileCount, string? Warning) ExtractEntries(
        IRarArchive archive,
        string destinationDirectory,
        CancellationToken cancellationToken,
        IProgress<string>? progress)
    {
        const int maximumReportedEntries = 5;
        var skippedEntries = new List<string>();
        var incompleteEntryCount = 0;
        var extractedFileCount = 0;
        var temporaryDirectoryParent = Path.GetDirectoryName(destinationDirectory)
            ?? throw new InvalidOperationException("Could not determine the extraction directory.");

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                continue;
            }

            var entryTemporaryDirectory = Path.Combine(
                temporaryDirectoryParent,
                $".{Path.GetFileName(destinationDirectory)}-entry-{Guid.NewGuid():N}");
            Directory.CreateDirectory(entryTemporaryDirectory);
            try
            {
                entry.WriteToDirectory(entryTemporaryDirectory, ExtractionOptions.SafeExtract);
                var extractedPaths = Directory.EnumerateFiles(
                    entryTemporaryDirectory,
                    "*",
                    SearchOption.AllDirectories).ToArray();
                foreach (var extractedPath in extractedPaths)
                {
                    var relativePath = Path.GetRelativePath(entryTemporaryDirectory, extractedPath);
                    var outputPath = GetAvailableOutputPath(destinationDirectory, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                    File.Move(extractedPath, outputPath);
                    extractedFileCount++;
                }
            }
            catch (Exception exception) when (exception is IncompleteArchiveException or ArchiveOperationException)
            {
                incompleteEntryCount++;
                var entryName = entry.Key ?? "unnamed entry";
                if (skippedEntries.Count < maximumReportedEntries)
                {
                    skippedEntries.Add($"{entryName}: {exception.Message}");
                }

                progress?.Report($"Skipped incomplete or damaged RAR entry: {entryName}.");
            }
            finally
            {
                if (Directory.Exists(entryTemporaryDirectory))
                {
                    Directory.Delete(entryTemporaryDirectory, recursive: true);
                }
            }
        }

        if (incompleteEntryCount == 0)
        {
            return (extractedFileCount, null);
        }

        var remainingCount = incompleteEntryCount - skippedEntries.Count;
        var remainingText = remainingCount > 0
            ? $"{Environment.NewLine}{remainingCount:N0} additional incomplete entries were skipped."
            : "";
        var details = string.Join(Environment.NewLine, skippedEntries);
        var warning = $"{incompleteEntryCount:N0} incomplete RAR entry/entries were skipped."
            + (details.Length == 0 ? "" : $"{Environment.NewLine}{details}")
            + remainingText;
        return (extractedFileCount, warning);
    }

    private static string GetAvailableOutputPath(string destinationDirectory, string relativePath)
    {
        var destinationRoot = Path.GetFullPath(destinationDirectory);
        var rootPrefix = Path.EndsInDirectorySeparator(destinationRoot)
            ? destinationRoot
            : destinationRoot + Path.DirectorySeparatorChar;
        var candidatePath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
        if (!candidatePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The archive contains an unsafe file path.");
        }

        if (!File.Exists(candidatePath) && !Directory.Exists(candidatePath))
        {
            return candidatePath;
        }

        var parentDirectory = Path.GetDirectoryName(candidatePath)!;
        var extension = Path.GetExtension(candidatePath);
        var fileName = Path.GetFileNameWithoutExtension(candidatePath);
        for (var suffix = 1; ; suffix++)
        {
            var availablePath = Path.Combine(parentDirectory, $"{fileName} ({suffix}){extension}");
            if (!File.Exists(availablePath) && !Directory.Exists(availablePath))
            {
                return availablePath;
            }
        }
    }

    private static string GetTemporaryDirectory(string archivePath)
    {
        var parentDirectory = Path.GetDirectoryName(archivePath)
            ?? throw new InvalidOperationException("Could not determine the archive directory.");
        var archiveName = Path.GetFileNameWithoutExtension(archivePath);
        return Path.Combine(parentDirectory, $".{archiveName}.extracting-{Guid.NewGuid():N}");
    }

    private static string MoveToAvailableDirectory(
        string temporaryDirectory,
        string archivePath,
        string outputFolderName)
    {
        var parentDirectory = Path.GetDirectoryName(archivePath)
            ?? throw new InvalidOperationException("Could not determine the archive directory.");

        for (var suffix = 1; suffix <= 1000; suffix++)
        {
            var folderName = suffix == 1 ? outputFolderName : $"{outputFolderName} ({suffix})";
            var outputDirectory = Path.Combine(parentDirectory, folderName);
            if (File.Exists(outputDirectory) || Directory.Exists(outputDirectory))
            {
                continue;
            }

            try
            {
                Directory.Move(temporaryDirectory, outputDirectory);
                return outputDirectory;
            }
            catch (IOException) when (File.Exists(outputDirectory) || Directory.Exists(outputDirectory))
            {
            }
        }

        throw new IOException("Could not find an unused folder for the extracted files.");
    }
}
