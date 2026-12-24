using System.Globalization;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed record DiskSpacePreflightResult(
    string Warning,
    long? EstimatedBytes,
    long? AvailableBytes);

public sealed class DiskSpacePreflightService
{
    private readonly Func<string, long> _getAvailableBytes;

    public DiskSpacePreflightService(Func<string, long>? getAvailableBytes = null)
    {
        _getAvailableBytes = getAvailableBytes ?? GetAvailableBytes;
    }

    public async Task<DiskSpacePreflightResult?> CheckAsync(
        IEnumerable<string> nzbPaths,
        string downloadPath,
        CancellationToken cancellationToken = default)
    {
        long estimatedBytes = 0;
        foreach (var path in nzbPaths)
        {
            var files = await NzbParser.ParseAsync(path, cancellationToken);
            foreach (var segment in files.SelectMany(file => file.Segments))
            {
                if (segment.EstimatedBytes is not long segmentBytes)
                {
                    return new DiskSpacePreflightResult(
                        "Could not estimate the NZB size because one or more segments do not declare their size.",
                        null,
                        null);
                }

                estimatedBytes = estimatedBytes > long.MaxValue - segmentBytes
                    ? long.MaxValue
                    : estimatedBytes + segmentBytes;
            }
        }

        long availableBytes;
        try
        {
            availableBytes = _getAvailableBytes(downloadPath);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return new DiskSpacePreflightResult(
                $"Could not check free disk space: {exception.Message}",
                estimatedBytes,
                null);
        }

        if (estimatedBytes <= availableBytes)
        {
            return null;
        }

        return new DiskSpacePreflightResult(
            $"Estimated NZB size ({FormatBytes(estimatedBytes)}) exceeds available disk space "
            + $"({FormatBytes(availableBytes)}).",
            estimatedBytes,
            availableBytes);
    }

    private static long GetAvailableBytes(string downloadPath)
    {
        var fullPath = Path.GetFullPath(downloadPath);
        var driveRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            throw new IOException("Could not determine the download drive.");
        }

        return new DriveInfo(driveRoot).AvailableFreeSpace;
    }

    private static string FormatBytes(long bytes)
    {
        const double bytesPerUnit = 1024;
        var size = (double)bytes;
        var units = new[] { "B", "KB", "MB", "GB", "TB" };
        var unitIndex = 0;
        while (size >= bytesPerUnit && unitIndex < units.Length - 1)
        {
            size /= bytesPerUnit;
            unitIndex++;
        }

        return $"{size.ToString("N1", CultureInfo.CurrentCulture)} {units[unitIndex]}";
    }
}
