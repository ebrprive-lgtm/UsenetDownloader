namespace UsenetDownloader.Services;

public sealed record AbandonedDataCandidate(
    string Path,
    string Kind,
    DateTimeOffset LastModifiedUtc,
    long SizeBytes,
    int FileCount);

public sealed record AbandonedDataPreview(
    IReadOnlyList<AbandonedDataCandidate> Candidates,
    IReadOnlyList<string> Warnings);

public sealed record AbandonedDataCleanupResult(
    IReadOnlyList<AbandonedDataCandidate> Candidates,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> Warnings);

public sealed class AbandonedDataCleanupService
{
    private const string ResumeDirectoryName = ".usenet-resume";
    private const string StagingDirectoryPrefix = "UsenetDownloader-Nzb-";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private readonly string _temporaryRoot;
    private readonly RelatedDownloadFilesService _relatedFilesService = new();

    public AbandonedDataCleanupService()
        : this(Path.GetTempPath())
    {
    }

    internal AbandonedDataCleanupService(string temporaryRoot) =>
        _temporaryRoot = Path.GetFullPath(temporaryRoot);

    public AbandonedDataPreview Preview(
        string downloadRoot,
        IEnumerable<string> protectedPaths,
        int minimumAgeDays,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadRoot);
        ArgumentNullException.ThrowIfNull(protectedPaths);
        if (minimumAgeDays is < 1 or > 3650)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumAgeDays));
        }

        var root = Path.GetFullPath(downloadRoot);
        var protectedPathSet = NormalizePaths(protectedPaths);
        var cutoff = now.AddDays(-minimumAgeDays);
        var candidates = new List<AbandonedDataCandidate>();
        var warnings = new List<string>();

        ScanDirectoryContainer(
            Path.Combine(root, ResumeDirectoryName),
            "*",
            name => Guid.TryParseExact(name, "N", out _),
            "Resume data",
            protectedPathSet,
            cutoff,
            candidates,
            warnings);
        ScanDirectoryContainer(
            _temporaryRoot,
            $"{StagingDirectoryPrefix}*",
            name => name.StartsWith(StagingDirectoryPrefix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(name[StagingDirectoryPrefix.Length..], "N", out _),
            "Staged NZB data",
            protectedPathSet,
            cutoff,
            candidates,
            warnings);

        return new AbandonedDataPreview(
            candidates.OrderBy(candidate => candidate.LastModifiedUtc).ThenBy(candidate => candidate.Path, PathComparer).ToArray(),
            warnings);
    }

    public AbandonedDataCleanupResult Cleanup(
        string downloadRoot,
        IEnumerable<string> protectedPaths,
        int minimumAgeDays,
        DateTimeOffset now,
        IEnumerable<string>? selectedPaths = null)
    {
        var preview = Preview(downloadRoot, protectedPaths, minimumAgeDays, now);
        var selectedPathSet = selectedPaths is null
            ? null
            : NormalizePaths(selectedPaths);
        var candidates = selectedPathSet is null
            ? preview.Candidates
            : preview.Candidates.Where(candidate => selectedPathSet.Contains(candidate.Path)).ToArray();

        var removedPaths = new List<string>();
        var warnings = preview.Warnings.ToList();
        foreach (var group in candidates.GroupBy(
            candidate => candidate.Kind == "Resume data"
                ? Path.GetFullPath(downloadRoot)
                : _temporaryRoot,
            PathComparer))
        {
            var result = _relatedFilesService.Remove(
                group.Key,
                [],
                group.Select(candidate => candidate.Path));
            removedPaths.AddRange(result.RemovedDirectories);
            warnings.AddRange(result.Warnings);
        }

        return new AbandonedDataCleanupResult(candidates, removedPaths, warnings);
    }

    private static void ScanDirectoryContainer(
        string containerPath,
        string searchPattern,
        Func<string, bool> isCandidateName,
        string kind,
        IReadOnlySet<string> protectedPaths,
        DateTimeOffset cutoff,
        ICollection<AbandonedDataCandidate> candidates,
        ICollection<string> warnings)
    {
        if (!Directory.Exists(containerPath))
        {
            return;
        }

        try
        {
            if ((File.GetAttributes(containerPath) & FileAttributes.ReparsePoint) != 0)
            {
                warnings.Add($"{Path.GetFileName(containerPath)} was skipped because it is a symbolic link or reparse point.");
                return;
            }

            foreach (var directoryPath in Directory.EnumerateDirectories(
                containerPath,
                searchPattern,
                SearchOption.TopDirectoryOnly))
            {
                if (!isCandidateName(Path.GetFileName(directoryPath))
                    || IsProtected(directoryPath, protectedPaths))
                {
                    continue;
                }

                try
                {
                    if (!TryMeasureDirectory(
                        directoryPath,
                        out var lastModifiedUtc,
                        out var sizeBytes,
                        out var fileCount))
                    {
                        warnings.Add($"{Path.GetFileName(directoryPath)} was skipped because it is a symbolic link or reparse point.");
                        continue;
                    }

                    if (lastModifiedUtc <= cutoff)
                    {
                        candidates.Add(new AbandonedDataCandidate(
                            Path.GetFullPath(directoryPath),
                            kind,
                            lastModifiedUtc,
                            sizeBytes,
                            fileCount));
                    }
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    warnings.Add($"{Path.GetFileName(directoryPath)} could not be inspected: {exception.Message}");
                }
            }
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            warnings.Add($"{Path.GetFileName(containerPath)} could not be inspected: {exception.Message}");
        }
    }

    private static bool TryMeasureDirectory(
        string directoryPath,
        out DateTimeOffset lastModifiedUtc,
        out long sizeBytes,
        out int fileCount)
    {
        var attributes = File.GetAttributes(directoryPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            lastModifiedUtc = default;
            sizeBytes = 0;
            fileCount = 0;
            return false;
        }

        var latestWriteUtc = File.GetLastWriteTimeUtc(directoryPath);
        sizeBytes = 0;
        fileCount = 0;
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(directoryPath);
        while (pendingDirectories.TryPop(out var currentDirectory))
        {
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(currentDirectory))
            {
                var entryAttributes = File.GetAttributes(entryPath);
                if ((entryAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                var entryWriteUtc = File.GetLastWriteTimeUtc(entryPath);
                if (entryWriteUtc > latestWriteUtc)
                {
                    latestWriteUtc = entryWriteUtc;
                }

                if ((entryAttributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(entryPath);
                    continue;
                }

                var fileLength = new FileInfo(entryPath).Length;
                sizeBytes = sizeBytes > long.MaxValue - fileLength
                    ? long.MaxValue
                    : sizeBytes + fileLength;
                fileCount = fileCount == int.MaxValue ? int.MaxValue : fileCount + 1;
            }
        }

        lastModifiedUtc = new DateTimeOffset(DateTime.SpecifyKind(latestWriteUtc, DateTimeKind.Utc));
        return true;
    }

    private static HashSet<string> NormalizePaths(IEnumerable<string> paths)
    {
        var normalized = new HashSet<string>(PathComparer);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                normalized.Add(Path.GetFullPath(path));
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                throw new ArgumentException("A tracked temporary or resume path is invalid.", nameof(paths), exception);
            }
        }

        return normalized;
    }

    private static bool IsProtected(
        string candidatePath,
        IReadOnlySet<string> protectedPaths)
    {
        var candidate = Path.GetFullPath(candidatePath);
        return protectedPaths.Any(path =>
            IsSameOrDescendant(candidate, path)
            || IsSameOrDescendant(path, candidate));
    }

    private static bool IsSameOrDescendant(string path, string parent)
    {
        var relativePath = Path.GetRelativePath(parent, path);
        return relativePath == "."
            || (!Path.IsPathRooted(relativePath)
                && relativePath != ".."
                && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static bool IsFileSystemException(Exception exception) =>
        exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException;
}
