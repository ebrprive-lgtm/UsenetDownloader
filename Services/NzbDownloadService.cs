using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public sealed class NzbDownloadService
{
    private const int MaximumUnavailableArticleDetails = 5;
    private const int MaximumTransientArticleRetries = 10;
    private const int MaximumRetryBackoffBaseSeconds = 60;
    private const int MaximumRetryDelaySeconds = 5 * 60;
    private const int OutputFingerprintSampleSize = 64 * 1024;
    private static readonly JsonSerializerOptions ResumeJsonOptions = new() { WriteIndented = true };
    private readonly ConcurrencyLimiter _connectionLimiter = new(8);
    private readonly ConcurrencyLimiter _downloadLimiter = new(2);
    private readonly BandwidthThrottle _bandwidthThrottle = new();

    public void UpdateLimits(ServerSettings settings)
    {
        _connectionLimiter.SetLimit(settings.MaxServerConnections);
        _downloadLimiter.SetLimit(settings.MaxSimultaneousDownloads);
        _bandwidthThrottle.SetLimit(settings.MaxDownloadSpeedKilobytesPerSecond);
    }

    public async Task<DownloadResult> DownloadAsync(
        string nzbPath,
        ServerSettings settings,
        string password,
        string resumeDirectory,
        Func<CancellationToken, Task> waitWhilePaused,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken,
        Action<string>? retryHistory = null)
    {
        using var downloadLease = await _downloadLimiter.AcquireAsync(cancellationToken);
        var stopwatch = Stopwatch.StartNew();
        progress.Report(new DownloadProgress(0, "Reading NZB"));
        Directory.CreateDirectory(settings.DownloadPath);
        var files = await NzbParser.ParseAsync(nzbPath, cancellationToken);
        var maxRetries = Math.Clamp(settings.MaxTransientArticleRetries, 0, MaximumTransientArticleRetries);
        var retryBackoffBaseSeconds = Math.Clamp(settings.RetryBackoffBaseSeconds, 0, MaximumRetryBackoffBaseSeconds);
        var nzbFingerprint = await NzbFingerprintService.ComputeAsync(nzbPath, cancellationToken);
        var stateDirectory = Path.Combine(resumeDirectory, nzbFingerprint);
        Directory.CreateDirectory(stateDirectory);
        var manifestPath = Path.Combine(stateDirectory, "resume.json");
        var manifest = await LoadResumeManifestAsync(
            manifestPath,
            nzbFingerprint,
            settings.DownloadPath,
            cancellationToken);
        var totalSegments = files.Sum(file => file.Segments.Count);
        var completedSegments = 0;
        var missingSegments = 0;
        long downloadedBytes = 0;
        long transferredBytes = 0;
        long successfulSegments = 0;
        var knownFileSizes = new long[files.Count];
        var incompleteFiles = 0;
        var incompleteFileNames = new List<string>();
        var resumeCleanupWarnings = new List<string>();
        var unavailableArticleDetails = new ConcurrentQueue<string>();
        var outputPaths = new List<string>();

        for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[fileIndex];
            if (TryGetExistingOutput(
                    manifest,
                    fileIndex,
                    settings.DownloadPath,
                    out var existingOutputPath))
            {
                outputPaths.Add(existingOutputPath);
                Interlocked.Add(ref completedSegments, file.Segments.Count);
                var existingSize = new FileInfo(existingOutputPath).Length;
                Interlocked.CompareExchange(ref knownFileSizes[fileIndex], existingSize, 0);
                Interlocked.Add(ref downloadedBytes, existingSize);
                Interlocked.Add(ref successfulSegments, file.Segments.Count);
                TryCleanupSegmentDirectory(
                    Path.Combine(stateDirectory, "segments", fileIndex.ToString("D4")),
                    file.Name,
                    resumeCleanupWarnings);
                progress.Report(CreateProgress(
                    file.Name,
                    totalSegments,
                    Volatile.Read(ref completedSegments),
                    Volatile.Read(ref missingSegments),
                    unavailableArticleDetails,
                    Volatile.Read(ref transferredBytes),
                    files,
                    knownFileSizes,
                    Volatile.Read(ref downloadedBytes),
                    Volatile.Read(ref successfulSegments)));
                continue;
            }

            var segmentsDirectory = Path.Combine(
                stateDirectory,
                "segments",
                fileIndex.ToString("D4"));
            Directory.CreateDirectory(segmentsDirectory);
            var segmentPaths = new string?[file.Segments.Count];
            var segmentMetadata = new YencArticleMetadata?[file.Segments.Count];
            var cachedSegmentCount = 0;
            for (var segmentIndex = 0; segmentIndex < file.Segments.Count; segmentIndex++)
            {
                var segment = file.Segments[segmentIndex];
                var segmentPath = Path.Combine(segmentsDirectory, $"{segmentIndex:D6}.part");
                var checkpointPath = Path.Combine(segmentsDirectory, $"{segmentIndex:D6}.json");
                var checkpoint = await TryLoadSegmentCheckpointAsync(
                    checkpointPath,
                    segmentPath,
                    segment,
                    file.Segments.Count,
                    totalSegments,
                    Volatile.Read(ref completedSegments),
                    file.Name,
                    progress,
                    cancellationToken);
                if (checkpoint is null)
                {
                    continue;
                }

                segmentPaths[segmentIndex] = segmentPath;
                segmentMetadata[segmentIndex] = checkpoint.Metadata;
                cachedSegmentCount++;
                Interlocked.Add(ref downloadedBytes, checkpoint.PayloadLength);
                Interlocked.Increment(ref successfulSegments);
                Interlocked.CompareExchange(
                    ref knownFileSizes[fileIndex],
                    checkpoint.Metadata.FileSize,
                    0);
            }

            if (cachedSegmentCount > 0)
            {
                Interlocked.Add(ref completedSegments, cachedSegmentCount);
                progress.Report(CreateProgress(
                    $"Resuming {file.Name} - {cachedSegmentCount:N0} saved segment(s)",
                    totalSegments,
                    Volatile.Read(ref completedSegments),
                    Volatile.Read(ref missingSegments),
                    unavailableArticleDetails,
                    Volatile.Read(ref transferredBytes),
                    files,
                    knownFileSizes,
                    Volatile.Read(ref downloadedBytes),
                    Volatile.Read(ref successfulSegments)));
            }

            var parallelOptions = new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = settings.ConnectionsPerDownload
            };

            await Parallel.ForEachAsync(
                Enumerable.Range(0, file.Segments.Count)
                    .Where(segmentIndex => segmentPaths[segmentIndex] is null),
                parallelOptions,
                async (segmentIndex, token) =>
                {
                    var segment = file.Segments[segmentIndex];
                    var segmentAttemptFinished = false;
                    try
                    {
                        YencArticle? article = null;
                        for (var attempt = 1; ; attempt++)
                        {
                            await waitWhilePaused(token);
                            try
                            {
                                using var connectionLease = await _connectionLimiter.AcquireAsync(token);
                                article = await NntpConnection.FetchArticleAsync(
                                    settings,
                                    password,
                                    segment.MessageId,
                                    token,
                                    _bandwidthThrottle);
                                break;
                            }
                            catch (NntpArticleUnavailableException exception)
                            {
                                RegisterUnavailableArticle(
                                    file,
                                    segment,
                                    unavailableArticleDetails,
                                    ref missingSegments,
                                    exception);
                                segmentAttemptFinished = true;
                                break;
                            }
                            catch (InvalidDataException exception)
                            {
                                RegisterUnavailableArticle(
                                    file,
                                    segment,
                                    unavailableArticleDetails,
                                    ref missingSegments,
                                    exception);
                                segmentAttemptFinished = true;
                                break;
                            }
                            catch (Exception exception) when (IsTransientNetworkFailure(exception))
                            {
                                if (attempt > maxRetries)
                                {
                                    throw new IOException(
                                        $"Article {segment.MessageId} failed after {attempt} attempt(s).",
                                        exception);
                                }

                                var delay = TimeSpan.FromSeconds(Math.Min(
                                    retryBackoffBaseSeconds * Math.Pow(2, attempt - 1),
                                    MaximumRetryDelaySeconds));
                                var retryMessage =
                                    $"Retrying {file.Name}, segment {segment.Number}/{file.Segments.Count} "
                                    + $"after a temporary NNTP failure (retry {attempt} of {maxRetries}; "
                                    + $"next attempt {attempt + 1} of {maxRetries + 1})";
                                retryHistory?.Invoke(retryMessage);
                                progress.Report(new DownloadProgress(
                                    totalSegments == 0
                                        ? 0
                                        : Volatile.Read(ref completedSegments) * 95d / totalSegments,
                                    retryMessage,
                                    Volatile.Read(ref missingSegments),
                                    null,
                                    Volatile.Read(ref transferredBytes),
                                    CalculateRemainingBytesEstimate(
                                        files,
                                        knownFileSizes,
                                        Volatile.Read(ref downloadedBytes),
                                        Volatile.Read(ref successfulSegments))));
                                await Task.Delay(delay, token);
                            }
                        }

                        if (article is not null)
                        {
                            var segmentPath = Path.Combine(
                                segmentsDirectory,
                                $"{segmentIndex:D6}.part");
                            var checkpointPath = Path.Combine(
                                segmentsDirectory,
                                $"{segmentIndex:D6}.json");
                            await SaveSegmentCheckpointAsync(
                                segmentPath,
                                checkpointPath,
                                segment.MessageId,
                                article,
                                token);
                            segmentPaths[segmentIndex] = segmentPath;
                            segmentMetadata[segmentIndex] = article.Metadata;
                            Interlocked.Add(ref downloadedBytes, article.Payload.LongLength);
                            Interlocked.Add(ref transferredBytes, article.Payload.LongLength);
                            Interlocked.Increment(ref successfulSegments);
                            if (article.Metadata.FileSize > 0)
                            {
                                Interlocked.CompareExchange(
                                    ref knownFileSizes[fileIndex],
                                    article.Metadata.FileSize,
                                    0);
                            }

                            segmentAttemptFinished = true;
                        }
                    }
                    finally
                    {
                        if (segmentAttemptFinished)
                        {
                            var completed = Interlocked.Increment(ref completedSegments);
                            progress.Report(CreateProgress(
                                file.Name,
                                totalSegments,
                                completed,
                                Volatile.Read(ref missingSegments),
                                unavailableArticleDetails,
                                Volatile.Read(ref transferredBytes),
                                files,
                                knownFileSizes,
                                Volatile.Read(ref downloadedBytes),
                                Volatile.Read(ref successfulSegments)));
                        }
                    }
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

            cancellationToken.ThrowIfCancellationRequested();
            var reusablePartialOutput = await FindReusablePartialOutputAsync(
                manifest,
                fileIndex,
                settings.DownloadPath,
                cancellationToken);
            string outputPath;
            string? temporaryOutputPath = null;
            FileStream outputStream;
            if (reusablePartialOutput is not null)
            {
                outputPath = reusablePartialOutput.Path;
                temporaryOutputPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
                outputStream = new FileStream(
                    temporaryOutputPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    true);
            }
            else
            {
                var createdOutput = CreateOutputFile(settings.DownloadPath, file.Name, cancellationToken);
                outputPath = createdOutput.Path;
                outputStream = createdOutput.Stream;
            }

            var outputCommitted = false;
            try
            {
                await using (outputStream)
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
                            await segmentStream.CopyToAsync(outputStream, 81920, cancellationToken);
                        }
                    }
                    else
                    {
                        outputStream.SetLength(partialFileSize);
                        for (var segmentIndex = 0; segmentIndex < segmentPaths.Length; segmentIndex++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var segmentPath = segmentPaths[segmentIndex];
                            var metadata = segmentMetadata[segmentIndex];
                            if (segmentPath is null || metadata?.PartBegin is not long partBegin)
                            {
                                continue;
                            }

                            outputStream.Position = partBegin - 1;
                            await using var segmentStream = new FileStream(
                                segmentPath,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.Read,
                                81920,
                                true);
                            await segmentStream.CopyToAsync(outputStream, 81920, cancellationToken);
                        }
                    }
                }

                if (reusablePartialOutput is not null)
                {
                    var currentOutputFingerprint = await ComputeOutputFingerprintAsync(
                        outputPath,
                        cancellationToken);
                    if (currentOutputFingerprint == reusablePartialOutput.Fingerprint)
                    {
                        File.Move(temporaryOutputPath!, outputPath, overwrite: true);
                    }
                    else
                    {
                        var replacementOutput = CreateOutputFile(
                            settings.DownloadPath,
                            file.Name,
                            cancellationToken);
                        var replacementCompleted = false;
                        try
                        {
                            await using (replacementOutput.Stream)
                            await using (var temporaryInput = new FileStream(
                                temporaryOutputPath!,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.Read,
                                81920,
                                true))
                            {
                                await temporaryInput.CopyToAsync(
                                    replacementOutput.Stream,
                                    81920,
                                    cancellationToken);
                            }

                            replacementCompleted = true;
                        }
                        finally
                        {
                            if (!replacementCompleted && File.Exists(replacementOutput.Path))
                            {
                                File.Delete(replacementOutput.Path);
                            }
                        }

                        outputPath = replacementOutput.Path;
                    }
                }

                outputCommitted = true;
                var outputFingerprint = await ComputeOutputFingerprintAsync(
                    outputPath,
                    cancellationToken);
                outputPaths.Add(outputPath);
                manifest.OutputFileNames[fileIndex] = new OutputArtifact(
                    Path.GetFileName(outputPath),
                    outputFingerprint,
                    fileMissingSegments == 0);
                await SaveResumeManifestAsync(manifestPath, manifest, cancellationToken);
                if (fileMissingSegments == 0)
                {
                    TryCleanupSegmentDirectory(
                        segmentsDirectory,
                        file.Name,
                        resumeCleanupWarnings);
                }
            }
            finally
            {
                if (temporaryOutputPath is not null && File.Exists(temporaryOutputPath))
                {
                    File.Delete(temporaryOutputPath);
                }

                if (!outputCommitted && reusablePartialOutput is null && File.Exists(outputPath))
                {
                    File.Delete(outputPath);
                }
            }
        }

        var summary = $"Downloaded {files.Count:N0} file(s).";
        var warningMessages = new List<string>();
        if (missingSegments > 0)
        {
            warningMessages.Add(
                $"{missingSegments:N0} article(s) were unavailable; {incompleteFiles:N0} file(s) are incomplete."
                + (incompleteFileNames.Count == 0
                    ? ""
                    : $" Incomplete files: {string.Join(", ", incompleteFileNames)}.")
                + Environment.NewLine
                + FormatUnavailableArticleDetails(missingSegments, unavailableArticleDetails));
        }

        warningMessages.AddRange(resumeCleanupWarnings);
        var warnings = string.Join(Environment.NewLine, warningMessages);

        progress.Report(new DownloadProgress(
            100,
            summary,
            missingSegments,
            warnings,
            Volatile.Read(ref transferredBytes),
            0));
        var completedDataBytes = outputPaths
            .Where(File.Exists)
            .Select(path => new FileInfo(path).Length)
            .Aggregate(0L, static (total, size) => total + size);
        return new DownloadResult(
            summary,
            !string.IsNullOrEmpty(warnings),
            outputPaths,
            warnings,
            missingSegments,
            completedDataBytes,
            stopwatch.Elapsed.TotalSeconds,
            Volatile.Read(ref transferredBytes));
    }

    private static async Task<OutputFingerprint> ComputeOutputFingerprintAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(path);
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            true);
        var firstLength = (int)Math.Min(fileInfo.Length, OutputFingerprintSampleSize);
        var firstSample = new byte[firstLength];
        await stream.ReadExactlyAsync(firstSample, cancellationToken);
        var lastLength = (int)Math.Min(
            OutputFingerprintSampleSize,
            Math.Max(0, fileInfo.Length - firstLength));
        var lastSample = new byte[lastLength];
        if (lastLength > 0)
        {
            stream.Seek(-lastLength, SeekOrigin.End);
            await stream.ReadExactlyAsync(lastSample, cancellationToken);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(firstSample);
        hash.AppendData(lastSample);
        return new OutputFingerprint(
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc.Ticks,
            Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static async Task<NzbResumeManifest> LoadResumeManifestAsync(
        string manifestPath,
        string fingerprint,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        var normalizedOutputDirectory = Path.GetFullPath(outputDirectory);
        if (!File.Exists(manifestPath))
        {
            return new NzbResumeManifest(fingerprint, normalizedOutputDirectory, []);
        }

        NzbResumeManifest? manifest;
        try
        {
            var json = await File.ReadAllTextAsync(manifestPath, cancellationToken);
            manifest = JsonSerializer.Deserialize<NzbResumeManifest>(json, ResumeJsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The saved segment-resume manifest is invalid.", exception);
        }

        if (manifest is null
            || manifest.OutputFileNames is null
            || string.IsNullOrWhiteSpace(manifest.OutputDirectory)
            || !string.Equals(manifest.NzbFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The saved segment-resume manifest does not match this NZB file.");
        }

        return string.Equals(
                Path.GetFullPath(manifest.OutputDirectory),
                normalizedOutputDirectory,
                StringComparison.OrdinalIgnoreCase)
            ? manifest
            : new NzbResumeManifest(fingerprint, normalizedOutputDirectory, []);
    }

    private static async Task SaveResumeManifestAsync(
        string manifestPath,
        NzbResumeManifest manifest,
        CancellationToken cancellationToken)
    {
        var temporaryPath = $"{manifestPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(manifest, ResumeJsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, manifestPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static bool TryGetExistingOutput(
        NzbResumeManifest manifest,
        int fileIndex,
        string outputDirectory,
        out string outputPath)
    {
        outputPath = "";
        if (!manifest.OutputFileNames.TryGetValue(fileIndex, out var artifact)
            || artifact is null
            || !artifact.IsComplete
            || !IsSafeOutputFileName(artifact.FileName))
        {
            return false;
        }

        var candidatePath = Path.Combine(outputDirectory, artifact.FileName);
        if (!File.Exists(candidatePath))
        {
            manifest.OutputFileNames.Remove(fileIndex);
            return false;
        }

        outputPath = candidatePath;
        return true;
    }

    private static async Task<ReusablePartialOutput?> FindReusablePartialOutputAsync(
        NzbResumeManifest manifest,
        int fileIndex,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        if (!manifest.OutputFileNames.TryGetValue(fileIndex, out var artifact)
            || artifact is null
            || artifact.IsComplete
            || !IsSafeOutputFileName(artifact.FileName))
        {
            return null;
        }

        var candidatePath = Path.Combine(outputDirectory, artifact.FileName);
        if (!File.Exists(candidatePath))
        {
            manifest.OutputFileNames.Remove(fileIndex);
            return null;
        }

        var currentFingerprint = await ComputeOutputFingerprintAsync(candidatePath, cancellationToken);
        if (currentFingerprint != artifact.Fingerprint)
        {
            manifest.OutputFileNames.Remove(fileIndex);
            return null;
        }

        return new ReusablePartialOutput(candidatePath, artifact.Fingerprint);
    }

    private static bool IsSafeOutputFileName(string fileName) =>
        !string.IsNullOrWhiteSpace(fileName)
        && string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);

    private static void TryCleanupSegmentDirectory(
        string segmentsDirectory,
        string fileName,
        ICollection<string> warnings)
    {
        if (!Directory.Exists(segmentsDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(segmentsDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add(
                $"Temporary resume cleanup for {fileName} was incomplete (access denied or files are in use). "
                + "Downloaded files are intact; remove leftover data from .usenet-resume if needed.");
        }
    }

    private static async Task<SegmentCheckpoint?> TryLoadSegmentCheckpointAsync(
        string checkpointPath,
        string segmentPath,
        NzbSegment segment,
        int totalParts,
        int totalSegments,
        int completedSegments,
        string fileName,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(checkpointPath) || !File.Exists(segmentPath))
        {
            return null;
        }

        SegmentCheckpoint? checkpoint;
        try
        {
            var json = await File.ReadAllTextAsync(checkpointPath, cancellationToken);
            checkpoint = JsonSerializer.Deserialize<SegmentCheckpoint>(json, ResumeJsonOptions);
        }
        catch (JsonException exception)
        {
            progress.Report(new DownloadProgress(
                totalSegments == 0 ? 0 : completedSegments * 95d / totalSegments,
                $"Discarding invalid saved checkpoint for {fileName}, segment {segment.Number}: {exception.Message}"));
            return null;
        }

        if (checkpoint is null
            || !string.Equals(checkpoint.MessageId, segment.MessageId, StringComparison.Ordinal)
            || checkpoint.Metadata is null
            || checkpoint.Metadata.FileSize < 1
            || checkpoint.PayloadLength < 1
            || checkpoint.Metadata.FileSize < checkpoint.PayloadLength
            || (checkpoint.Metadata.PartNumber is int partNumber && partNumber != segment.Number)
            || (checkpoint.Metadata.TotalParts is int checkpointParts && checkpointParts != totalParts)
            || new FileInfo(segmentPath).Length != checkpoint.PayloadLength)
        {
            progress.Report(new DownloadProgress(
                totalSegments == 0 ? 0 : completedSegments * 95d / totalSegments,
                $"Discarding invalid saved checkpoint for {fileName}, segment {segment.Number}"));
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return checkpoint;
    }

    private static async Task SaveSegmentCheckpointAsync(
        string segmentPath,
        string checkpointPath,
        string messageId,
        YencArticle article,
        CancellationToken cancellationToken)
    {
        var temporarySegmentPath = $"{segmentPath}.{Guid.NewGuid():N}.tmp";
        var temporaryCheckpointPath = $"{checkpointPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporarySegmentPath, article.Payload, cancellationToken);
            File.Move(temporarySegmentPath, segmentPath, overwrite: true);
            var checkpoint = new SegmentCheckpoint(
                messageId,
                article.Payload.LongLength,
                article.Metadata);
            var json = JsonSerializer.Serialize(checkpoint, ResumeJsonOptions);
            await File.WriteAllTextAsync(temporaryCheckpointPath, json, cancellationToken);
            File.Move(temporaryCheckpointPath, checkpointPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporarySegmentPath))
            {
                File.Delete(temporarySegmentPath);
            }

            if (File.Exists(temporaryCheckpointPath))
            {
                File.Delete(temporaryCheckpointPath);
            }
        }
    }

    private static bool IsTransientNetworkFailure(Exception exception)
    {
        if (exception is SocketException or NntpTransientFailureException)
        {
            return true;
        }

        return exception is IOException
            && exception is not InvalidDataException
            and not NntpArticleUnavailableException
            and not NntpPermanentFailureException;
    }

    private static void RegisterUnavailableArticle(
        NzbFile file,
        NzbSegment segment,
        ConcurrentQueue<string> unavailableArticleDetails,
        ref int missingSegments,
        Exception exception)
    {
        var unavailableCount = Interlocked.Increment(ref missingSegments);
        if (unavailableCount <= MaximumUnavailableArticleDetails)
        {
            unavailableArticleDetails.Enqueue(
                $"{file.Name}, segment {segment.Number}/{file.Segments.Count} "
                + $"({segment.MessageId}): {exception.Message}");
        }
    }

    private static DownloadProgress CreateProgress(
        string fileName,
        int totalSegments,
        int completedSegments,
        int unavailableSegments,
        ConcurrentQueue<string> unavailableArticleDetails,
        long transferredBytes,
        IReadOnlyList<NzbFile> files,
        long[] knownFileSizes,
        long downloadedBytes,
        long successfulSegments)
    {
        var percentage = totalSegments == 0 ? 0 : completedSegments * 95d / totalSegments;
        var status = unavailableSegments == 0
            ? $"Downloading {fileName} - {completedSegments:N0}/{totalSegments:N0} segments"
            : $"Downloading {fileName} - {completedSegments:N0}/{totalSegments:N0} segments ({unavailableSegments:N0} unavailable)";
        return new DownloadProgress(
            percentage,
            status,
            unavailableSegments,
            unavailableSegments == 0
                ? null
                : FormatUnavailableArticleDetails(unavailableSegments, unavailableArticleDetails),
            transferredBytes,
            CalculateRemainingBytesEstimate(files, knownFileSizes, downloadedBytes, successfulSegments));
    }

    private static long? CalculateRemainingBytesEstimate(
        IReadOnlyList<NzbFile> files,
        long[] knownFileSizes,
        long downloadedBytes,
        long successfulSegments)
    {
        double estimatedTotalBytes = 0;
        var unknownSegmentCount = 0;
        for (var index = 0; index < files.Count; index++)
        {
            var knownSize = Volatile.Read(ref knownFileSizes[index]);
            if (knownSize > 0)
            {
                estimatedTotalBytes += knownSize;
            }
            else
            {
                unknownSegmentCount += files[index].Segments.Count;
            }
        }

        if (unknownSegmentCount > 0 && successfulSegments > 0)
        {
            estimatedTotalBytes += downloadedBytes / (double)successfulSegments * unknownSegmentCount;
        }

        if (estimatedTotalBytes <= 0)
        {
            return null;
        }

        var remaining = Math.Max(0, estimatedTotalBytes - downloadedBytes);
        return remaining >= long.MaxValue ? long.MaxValue : (long)remaining;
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

    private sealed record NzbResumeManifest(
        string NzbFingerprint,
        string OutputDirectory,
        Dictionary<int, OutputArtifact> OutputFileNames);

    private sealed record OutputArtifact(string FileName, OutputFingerprint Fingerprint, bool IsComplete);

    private sealed record OutputFingerprint(long Length, long LastWriteUtcTicks, string SampleHash);

    private sealed record ReusablePartialOutput(string Path, OutputFingerprint Fingerprint);

    private sealed record SegmentCheckpoint(
        string MessageId,
        long PayloadLength,
        YencArticleMetadata Metadata);
}
