namespace UsenetDownloader.Services;

public sealed record RelatedFileRemovalResult(
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> RemovedDirectories,
    IReadOnlyList<string> Warnings);

public sealed class RelatedDownloadFilesService
{
    public RelatedFileRemovalResult Remove(
        string downloadRoot,
        IEnumerable<string> filePaths,
        IEnumerable<string> directoryPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadRoot);
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(directoryPaths);

        var root = Path.GetFullPath(downloadRoot);
        var removedFiles = new List<string>();
        var removedDirectories = new List<string>();
        var warnings = new List<string>();

        foreach (var candidate in filePaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!TryGetContainedPath(root, candidate, out var fullPath, out var warning))
            {
                warnings.Add(warning);
                continue;
            }

            try
            {
                if (Directory.Exists(fullPath))
                {
                    warnings.Add($"{Path.GetFileName(fullPath)} was not removed because it is a directory.");
                    continue;
                }

                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }

                removedFiles.Add(fullPath);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                warnings.Add($"{Path.GetFileName(fullPath)} could not be removed: {exception.Message}");
            }
        }

        foreach (var candidate in directoryPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!TryGetContainedPath(root, candidate, out var fullPath, out var warning))
            {
                warnings.Add(warning);
                continue;
            }

            try
            {
                if (Directory.Exists(fullPath))
                {
                    DeleteDirectoryWithoutFollowingLinks(fullPath);
                }

                removedDirectories.Add(fullPath);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                warnings.Add($"{Path.GetFileName(fullPath)} could not be removed: {exception.Message}");
            }
        }

        return new RelatedFileRemovalResult(removedFiles, removedDirectories, warnings);
    }

    private static bool TryGetContainedPath(
        string root,
        string candidate,
        out string fullPath,
        out string warning)
    {
        fullPath = "";
        warning = "";
        try
        {
            fullPath = Path.GetFullPath(candidate);
            var rootPrefix = Path.EndsInDirectorySeparator(root)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                warning = $"{Path.GetFileName(candidate)} was kept because it is outside the current download folder.";
                return false;
            }

            var relativeDirectory = Path.GetRelativePath(root, Path.GetDirectoryName(fullPath) ?? root);
            var currentDirectory = root;
            foreach (var segment in relativeDirectory.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries))
            {
                currentDirectory = Path.Combine(currentDirectory, segment);
                if ((Directory.Exists(currentDirectory) || File.Exists(currentDirectory))
                    && (File.GetAttributes(currentDirectory) & FileAttributes.ReparsePoint) != 0)
                {
                    warning = $"{Path.GetFileName(candidate)} was kept because its path passes through a symbolic link or reparse point.";
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException
            or UnauthorizedAccessException)
        {
            warning = $"A related path was kept because it is invalid: {exception.Message}";
            return false;
        }
    }

    private static void DeleteDirectoryWithoutFollowingLinks(string directoryPath)
    {
        var attributes = File.GetAttributes(directoryPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(directoryPath);
            return;
        }

        foreach (var childPath in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            var childAttributes = File.GetAttributes(childPath);
            if ((childAttributes & FileAttributes.Directory) != 0)
            {
                DeleteDirectoryWithoutFollowingLinks(childPath);
            }
            else
            {
                File.Delete(childPath);
            }
        }

        Directory.Delete(directoryPath);
    }
}
