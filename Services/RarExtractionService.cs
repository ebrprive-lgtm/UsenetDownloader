using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace UsenetDownloader.Services;

public sealed class RarExtractionService
{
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
            var password = passwords[passwordIndex];
            progress?.Report(password is null
                ? "Trying extraction without a password."
                : $"Trying archive password {passwordIndex + 1} of {passwords.Count}.");
            var temporaryDirectory = GetTemporaryDirectory(archivePath);
            try
            {
                Directory.CreateDirectory(temporaryDirectory);
                using var archive = RarArchive.OpenArchive(
                    archivePath,
                    new ReaderOptions { Password = password ?? string.Empty });
                archive.WriteToDirectory(temporaryDirectory, ExtractionOptions.SafeExtract);
                progress?.Report(password is null
                    ? "Extraction succeeded without a password."
                    : $"Archive password attempt {passwordIndex + 1} succeeded.");
                return (MoveToAvailableDirectory(temporaryDirectory, archivePath, outputFolderName), null);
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
