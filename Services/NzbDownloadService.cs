using System.Collections.Concurrent;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed class NzbDownloadService
{
    private const int MaximumUnavailableArticleDetails = 5;
    private readonly ConcurrencyLimiter _connectionLimiter = new(8);
    private readonly ConcurrencyLimiter _downloadLimiter = new(2);

    public void UpdateLimits(ServerSettings settings)
    {
        _connectionLimiter.SetLimit(settings.MaxServerConnections);
        _downloadLimiter.SetLimit(settings.MaxSimultaneousDownloads);
    }

    public async Task<DownloadResult> DownloadAsync(
        string nzbPath,
        ServerSettings settings,
        string password,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken)
    {
        using var downloadLease = await _downloadLimiter.AcquireAsync(cancellationToken);
        progress.Report(new DownloadProgress(0, "Reading NZB"));
        Directory.CreateDirectory(settings.DownloadPath);
        var files = await NzbParser.ParseAsync(nzbPath, cancellationToken);
        var totalSegments = files.Sum(file => file.Segments.Count);
        var completedSegments = 0;
        var missingSegments = 0;
        var incompleteFiles = 0;
        var incompleteFileNames = new List<string>();
        var unavailableArticleDetails = new ConcurrentQueue<string>();
        var outputPaths = new List<string>();
        var temporaryDirectory = Path.Combine(settings.DownloadPath, $".usenet-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = files[fileIndex];
                var segmentsDirectory = Path.Combine(temporaryDirectory, fileIndex.ToString("D4"));
                Directory.CreateDirectory(segmentsDirectory);
                var segmentPaths = new string?[file.Segments.Count];
                var segmentMetadata = new YencArticleMetadata?[file.Segments.Count];
                var parallelOptions = new ParallelOptions
                {
                    CancellationToken = cancellationToken,
                    MaxDegreeOfParallelism = settings.ConnectionsPerDownload
                };

                await Parallel.ForEachAsync(
                    Enumerable.Range(0, file.Segments.Count),
                    parallelOptions,
                    async (segmentIndex, token) =>
                    {
                        using var connectionLease = await _connectionLimiter.AcquireAsync(token);
                        var segment = file.Segments[segmentIndex];
                        try
                        {
                            var article = await NntpConnection.FetchArticleAsync(
                                settings,
                                password,
                                segment.MessageId,
                                token);
                            var segmentPath = Path.Combine(segmentsDirectory, $"{segmentIndex:D6}.part");
                            await File.WriteAllBytesAsync(segmentPath, article.Payload, token);
                            segmentPaths[segmentIndex] = segmentPath;
                            segmentMetadata[segmentIndex] = article.Metadata;
                        }
                        catch (Exception exception) when (exception is NntpArticleUnavailableException
                            or InvalidDataException)
                        {
                            var unavailableCount = Interlocked.Increment(ref missingSegments);
                            if (unavailableCount <= MaximumUnavailableArticleDetails)
                            {
                                unavailableArticleDetails.Enqueue(
                                    $"{file.Name}, segment {segment.Number}/{file.Segments.Count} "
                                    + $"({segment.MessageId}): {exception.Message}");
                            }
                        }

                        var completed = Interlocked.Increment(ref completedSegments);
                        var percentage = totalSegments == 0 ? 0 : completed * 95d / totalSegments;
                        var unavailable = Volatile.Read(ref missingSegments);
                        progress.Report(new DownloadProgress(
                            percentage,
                            unavailable == 0
                                ? $"Downloading {file.Name} - {completed:N0}/{totalSegments:N0} segments"
                                : $"Downloading {file.Name} - {completed:N0}/{totalSegments:N0} segments ({unavailable:N0} unavailable)",
                            unavailable,
                            unavailable == 0
                                ? null
                                : FormatUnavailableArticleDetails(unavailable, unavailableArticleDetails)));
                    });

                var fileMissingSegments = segmentPaths.Count(path => path is null);
                var partialFileSize = 0L;
                if (fileMissingSegments > 0
                    && !TryGetPartialFileSize(file, segmentMetadata, out partialFileSize))
                {
                    incompleteFiles++;
                    incompleteFileNames.Add(file.Name);
                    continue;
                }

                var outputPath = CreateOutputFile(settings.DownloadPath, file.Name, cancellationToken);
                var outputCompleted = false;
                try
                {
                    await using (var output = outputPath.Stream)
                    {
                        if (fileMissingSegments == 0)
                        {
                            foreach (var segmentPath in segmentPaths)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                await using var segmentStream = new FileStream(
                                    segmentPath ?? throw new InvalidDataException("A downloaded segment is missing."),
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.Read,
                                    81920,
                                    true);
                                await segmentStream.CopyToAsync(output, 81920, cancellationToken);
                            }
                        }
                        else
                        {
                            output.SetLength(partialFileSize);
                            for (var segmentIndex = 0; segmentIndex < segmentPaths.Length; segmentIndex++)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                var segmentPath = segmentPaths[segmentIndex];
                                var metadata = segmentMetadata[segmentIndex];
                                if (segmentPath is null || metadata?.PartBegin is not long partBegin)
                                {
                                    continue;
                                }

                                output.Position = partBegin - 1;
                                await using var segmentStream = new FileStream(
                                    segmentPath,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.Read,
                                    81920,
                                    true);
                                await segmentStream.CopyToAsync(output, 81920, cancellationToken);
                            }
                        }
                    }

                    outputCompleted = true;
                    outputPaths.Add(outputPath.Path);
                }
                finally
                {
                    if (!outputCompleted)
                    {
                        File.Delete(outputPath.Path);
                    }
                }
            }

            var summary = $"Downloaded {files.Count:N0} file(s).";
            var warnings = missingSegments > 0
                ? $"{missingSegments:N0} article(s) were unavailable; {incompleteFiles:N0} file(s) could not be assembled."
                    + (incompleteFileNames.Count == 0
                        ? ""
                        : $" Files not assembled: {string.Join(", ", incompleteFileNames)}.")
                    + Environment.NewLine
                    + FormatUnavailableArticleDetails(missingSegments, unavailableArticleDetails)
                : "";

            progress.Report(new DownloadProgress(100, summary, missingSegments));
            return new DownloadResult(
                summary,
                !string.IsNullOrEmpty(warnings),
                outputPaths,
                warnings);
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    private static string FormatUnavailableArticleDetails(
        int unavailableCount,
        ConcurrentQueue<string> unavailableArticleDetails)
    {
        var details = unavailableArticleDetails.ToArray();
        if (details.Length == 0)
        {
            return "";
        }

        var remainingCount = unavailableCount - details.Length;
        var remainingText = remainingCount > 0
            ? $" ({remainingCount:N0} more not shown)"
            : "";
        return $"Unavailable article details:{Environment.NewLine}"
            + string.Join(Environment.NewLine, details)
            + remainingText;
    }

    private static bool TryGetPartialFileSize(
        NzbFile file,
        IReadOnlyList<YencArticleMetadata?> segmentMetadata,
        out long fileSize)
    {
        fileSize = 0;
        if (file.Segments.Count < 2
            || !file.Segments.Select(segment => segment.Number)
                .SequenceEqual(Enumerable.Range(1, file.Segments.Count)))
        {
            return false;
        }

        var firstMetadata = segmentMetadata.FirstOrDefault(metadata => metadata is not null);
        if (firstMetadata?.TotalParts != file.Segments.Count
            || firstMetadata.FileSize < 1)
        {
            return false;
        }

        fileSize = firstMetadata.FileSize;
        var ranges = new List<(long Begin, long End)>();
        for (var index = 0; index < segmentMetadata.Count; index++)
        {
            var metadata = segmentMetadata[index];
            if (metadata is null)
            {
                continue;
            }

            if (metadata.FileSize != fileSize
                || metadata.PartNumber != file.Segments[index].Number
                || metadata.TotalParts != file.Segments.Count
                || metadata.PartBegin is not long begin
                || metadata.PartEnd is not long end
                || begin < 1
                || end < begin
                || end > fileSize)
            {
                return false;
            }

            ranges.Add((begin, end));
        }

        if (ranges.Count == 0)
        {
            return false;
        }

        var previousEnd = 0L;
        foreach (var range in ranges.OrderBy(range => range.Begin))
        {
            if (range.Begin <= previousEnd)
            {
                return false;
            }

            previousEnd = range.End;
        }

        return true;
    }

    private static (string Path, FileStream Stream) CreateOutputFile(
        string outputDirectory,
        string fileName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var safeName = Path.GetFileName(fileName);
        var extension = Path.GetExtension(safeName);
        var baseName = Path.GetFileNameWithoutExtension(safeName);
        for (var suffix = 0; ; suffix++)
        {
            var candidateName = suffix == 0
                ? safeName
                : $"{baseName} ({suffix}){extension}";
            var candidatePath = Path.Combine(outputDirectory, candidateName);
            try
            {
                var stream = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                return (candidatePath, stream);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
            }
        }
    }
}
