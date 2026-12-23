using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed class NzbArchiveImportService
{
    private const long MaximumNzbSize = 32 * 1024 * 1024;
    private const long MaximumTotalNzbSize = 128 * 1024 * 1024;

    public async Task<IReadOnlyList<NzbImportFile>> ExtractNzbsAsync(
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        var stagedFiles = new List<NzbImportFile>();
        try
        {
            using var archive = RarArchive.OpenArchive(archivePath);
            var entries = archive.Entries
                .Where(entry => !entry.IsDirectory
                    && entry.Key is { } key
                    && string.Equals(Path.GetExtension(key), ".nzb", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            long totalExtracted = 0;
            for (var index = 0; index < entries.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                var entryKey = entry.Key ?? string.Empty;
                if (entry.Size < 0 || entry.Size > MaximumNzbSize
                    || entry.Size > MaximumTotalNzbSize - totalExtracted)
                {
                    throw new InvalidDataException(
                        $"The NZB entry '{GetDisplayName(entryKey, index)}' exceeds the archive import size limit.");
                }

                var displayName = GetDisplayName(entryKey, index);
                var temporaryDirectory = Path.Combine(
                    Path.GetTempPath(),
                    $"UsenetDownloader-Nzb-{Guid.NewGuid():N}");
                Directory.CreateDirectory(temporaryDirectory);
                var stagedPath = Path.Combine(temporaryDirectory, $"entry-{index:D4}.nzb");
                stagedFiles.Add(new NzbImportFile(stagedPath, displayName, temporaryDirectory));

                await using var source = await entry.OpenEntryStreamAsync(cancellationToken);
                await using var destination = new FileStream(
                    stagedPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                var copied = await CopyNzbEntryAsync(
                    source,
                    destination,
                    displayName,
                    totalExtracted,
                    cancellationToken);
                if (copied != entry.Size)
                {
                    throw new InvalidDataException(
                        $"The NZB entry '{displayName}' did not match its declared size.");
                }

                totalExtracted += copied;
            }

            return stagedFiles;
        }
        catch (OperationCanceledException)
        {
            CleanupStagedFiles(stagedFiles);
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or SharpCompress.Common.CryptographicException
            or InvalidFormatException)
        {
            CleanupStagedFiles(stagedFiles);
            throw new InvalidDataException(
                $"Could not extract NZB files from '{Path.GetFileName(archivePath)}': {exception.Message}",
                exception);
        }
    }

    public static void CleanupStagedFiles(IEnumerable<NzbImportFile> files)
    {
        var failures = new List<string>();
        foreach (var directory in files
            .Select(file => file.TemporaryDirectory)
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{directory}: {exception.Message}");
            }
        }

        if (failures.Count > 0)
        {
            throw new IOException($"Could not remove staged NZB files: {string.Join("; ", failures)}");
        }
    }

    private static async Task<long> CopyNzbEntryAsync(
        Stream source,
        Stream destination,
        string entryName,
        long previousTotal,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long copied = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            copied += read;
            if (copied > MaximumNzbSize || previousTotal + copied > MaximumTotalNzbSize)
            {
                throw new InvalidDataException(
                    $"The NZB entry '{entryName}' exceeds the archive import size limit.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (copied == 0)
        {
            throw new InvalidDataException($"The NZB entry '{entryName}' is empty.");
        }

        return copied;
    }

    private static string GetDisplayName(string entryKey, int index)
    {
        var basename = entryKey.Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault() ?? "";
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeName = new string(basename
            .Select(character => char.IsControl(character) || invalidCharacters.Contains(character) ? '_' : character)
            .ToArray());
        return string.IsNullOrWhiteSpace(safeName) ? $"embedded-{index + 1:D4}.nzb" : safeName;
    }
}
