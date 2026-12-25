using System.Text.Json;

namespace UsenetDownloader.Services;

public sealed record RetentionScheduleResult(int ScheduledFileCount, IReadOnlyList<string> Warnings);

public sealed record RetentionCleanupResult(
    int RemovedFileCount,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> Warnings);

public sealed class VerifiedFileRetentionService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _schedulePath;

    public VerifiedFileRetentionService()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UsenetDownloader",
            "verified-file-retention.json"))
    {
    }

    internal VerifiedFileRetentionService(string schedulePath) =>
        _schedulePath = Path.GetFullPath(schedulePath);

    public RetentionScheduleResult Schedule(
        IEnumerable<string> filePaths,
        string downloadRoot,
        int retentionDays,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadRoot);
        if (retentionDays is < 1 or > 3650)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionDays));
        }

        lock (_gate)
        {
            var pending = Load();
            var warnings = new List<string>();
            var scheduledCount = 0;
            var changed = false;
            var deleteAfter = now.AddDays(retentionDays);
            var root = Path.GetFullPath(downloadRoot);
            foreach (var candidate in filePaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!TryNormalizeSafePath(candidate, root, out var fullPath, out var error))
                {
                    warnings.Add(error);
                    continue;
                }

                if (!File.Exists(fullPath))
                {
                    continue;
                }

                var existingIndex = pending.FindIndex(item =>
                    string.Equals(item.Path, fullPath, StringComparison.OrdinalIgnoreCase));
                if (existingIndex >= 0)
                {
                    if (pending[existingIndex].DeleteAfter > deleteAfter)
                    {
                        pending[existingIndex] = pending[existingIndex] with { DeleteAfter = deleteAfter };
                        changed = true;
                    }

                    continue;
                }

                pending.Add(new PendingCleanup(fullPath, root, deleteAfter));
                scheduledCount++;
                changed = true;
            }

            if (changed)
            {
                Save(pending);
            }

            return new RetentionScheduleResult(scheduledCount, warnings);
        }
    }

    public RetentionCleanupResult CleanupDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            var pending = Load();
            var warnings = new List<string>();
            var removedPaths = new List<string>();
            var removedFileCount = 0;
            var changed = false;

            for (var index = pending.Count - 1; index >= 0; index--)
            {
                var item = pending[index];
                if (item.DeleteAfter > now)
                {
                    continue;
                }

                if (!TryNormalizeSafePath(item.Path, item.DownloadRoot, out var fullPath, out var error))
                {
                    warnings.Add(error);
                    pending.RemoveAt(index);
                    changed = true;
                    continue;
                }

                if (!File.Exists(fullPath))
                {
                    pending.RemoveAt(index);
                    changed = true;
                    continue;
                }

                try
                {
                    File.Delete(fullPath);
                    pending.RemoveAt(index);
                    removedFileCount++;
                    removedPaths.Add(fullPath);
                    changed = true;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException)
                {
                    warnings.Add($"{Path.GetFileName(fullPath)} could not be removed: {exception.Message}");
                }
            }

            if (changed)
            {
                Save(pending);
            }

            return new RetentionCleanupResult(removedFileCount, removedPaths, warnings);
        }
    }

    private List<PendingCleanup> Load()
    {
        if (!File.Exists(_schedulePath))
        {
            return [];
        }

        var json = File.ReadAllText(_schedulePath);
        return JsonSerializer.Deserialize<List<PendingCleanup>>(json, JsonOptions)
            ?? throw new InvalidDataException("The verified-file cleanup schedule is empty or invalid.");
    }

    private void Save(IReadOnlyList<PendingCleanup> pending)
    {
        var directory = Path.GetDirectoryName(_schedulePath)
            ?? throw new InvalidOperationException("Could not determine the cleanup schedule directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{_schedulePath}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(pending, JsonOptions));
            File.Move(temporaryPath, _schedulePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static bool TryNormalizeSafePath(
        string candidate,
        string root,
        out string fullPath,
        out string error)
    {
        fullPath = "";
        error = "";
        try
        {
            var normalizedRoot = Path.GetFullPath(root).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            fullPath = Path.GetFullPath(candidate);
            var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                || !IsEligibleExtension(fullPath))
            {
                error = $"{Path.GetFileName(candidate)} was not scheduled because it is outside the download folder or is not a supported archive/recovery file.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = $"A file could not be scheduled for retention: {exception.Message}";
            return false;
        }
    }

    private static bool IsEligibleExtension(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".par2", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var fileName = Path.GetFileName(path);
        var dotIndex = fileName.LastIndexOf('.');
        return dotIndex >= 0
            && fileName.Length - dotIndex == 4
            && fileName[dotIndex + 1] is 'r' or 'R'
            && char.IsAsciiDigit(fileName[dotIndex + 2])
            && char.IsAsciiDigit(fileName[dotIndex + 3]);
    }

    private sealed record PendingCleanup(string Path, string DownloadRoot, DateTimeOffset DeleteAfter);
}
