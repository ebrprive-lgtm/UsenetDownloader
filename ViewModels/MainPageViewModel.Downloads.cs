using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Xml;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.ViewModels;

public partial class MainPageViewModel
{
    private readonly Par2RecoveryService _par2RecoveryService = new();
    private readonly RarExtractionService _rarExtractionService = new();
    private readonly DiskSpacePreflightService _diskSpacePreflightService = new();
    private readonly WindowsNotificationService _notificationService = new();
    private readonly SemaphoreSlim _downloadRecoveryGate = new(1, 1);
    private readonly SemaphoreSlim _nzbImportGate = new(1, 1);
    private readonly HashSet<string> _pendingNzbPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<DownloadEntry, QueuedDownload> _queuedDownloadJobs = [];
    private int _activeDownloadCount;
    private int _maximumSimultaneousDownloads = 2;
    private bool _isQueuePaused;

    private sealed record QueuedDownload(
        string Path,
        ServerSettings Settings,
        string Password,
        bool IsRetry);

    private void ApplySettings(ServerSettings settings)
    {
        _downloadService.UpdateLimits(settings);
        _maximumSimultaneousDownloads = settings.MaxSimultaneousDownloads;
        _verifiedFileRetentionDays = settings.VerifiedFileRetentionDays;
        _autoCleanupAbandonedData = settings.AutoCleanupAbandonedData;
        _abandonedDataRetentionDays = settings.AbandonedDataRetentionDays;
        OnPropertyChanged(nameof(VerifiedFileRetentionDays));
        if (_downloadHistoryLoaded && _autoCleanupAbandonedData)
        {
            _ = RunAbandonedDataCleanupAsync();
        }

        StartQueuedDownloads();
    }

    public void NotifyAddNzbAttempt() => MainStatus = GetAddNzbNotice();

    public bool IsNzbAlreadyQueued(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return _pendingNzbPaths.Contains(fullPath)
            || Downloads.Any(download =>
                string.Equals(download.SourcePath, fullPath, StringComparison.OrdinalIgnoreCase));
    }

    public bool CanPauseQueue =>
        !_isQueuePaused && Downloads.Any(download => download.Status is "Queued" or "Downloading");

    public bool CanResumeQueue => _isQueuePaused || Downloads.Any(download => download.IsPaused);

    public void PauseAllDownloads()
    {
        if (!CanPauseQueue)
        {
            return;
        }

        _isQueuePaused = true;
        foreach (var entry in Downloads.Where(download => download.Status == "Downloading"))
        {
            if (entry.Pause())
            {
                LogDownloadEvent(entry, "Download paused with the queue.");
            }
        }

        OnPropertyChanged(nameof(CanPauseQueue));
        OnPropertyChanged(nameof(CanResumeQueue));
        MainStatus = "Download queue paused. Active downloads pause between article requests.";
    }

    public void ResumeAllDownloads()
    {
        if (!CanResumeQueue)
        {
            return;
        }

        _isQueuePaused = false;
        foreach (var entry in Downloads.Where(download => download.IsPaused))
        {
            if (entry.Resume())
            {
                LogDownloadEvent(entry, "Download resumed with the queue.");
            }
        }

        OnPropertyChanged(nameof(CanPauseQueue));
        OnPropertyChanged(nameof(CanResumeQueue));
        StartQueuedDownloads();
        MainStatus = "Download queue resumed.";
    }

    public void RemoveDownload(DownloadEntry entry)
    {
        if (entry.IsActive)
        {
            return;
        }

        if (Downloads.Remove(entry))
        {
            CleanupStagingDirectory(entry.TemporaryDirectory, entry);
            CleanupResumeDirectory(entry);
        }
    }

    public void CancelOrRemoveDownload(DownloadEntry entry)
    {
        if (entry.Status == "Queued" && _queuedDownloadJobs.Remove(entry))
        {
            entry.Cancel();
            entry.Status = "Cancelled";
            entry.ProgressText = "Cancelled before the download started";
            LogDownloadEvent(entry, "Download cancelled while waiting in the queue.");
            entry.CompleteDownloadAttempt();
            StartQueuedDownloads();
            return;
        }

        if (entry.IsActive)
        {
            entry.Cancel();
            return;
        }

        RemoveDownload(entry);
    }

    public void MoveQueuedDownload(DownloadEntry entry, int offset)
    {
        if (!entry.CanReorder || !Downloads.Contains(entry))
        {
            return;
        }

        var queuedEntries = Downloads.Where(download => download.CanReorder).ToList();
        var currentIndex = queuedEntries.IndexOf(entry);
        var targetIndex = currentIndex + offset;
        if (currentIndex < 0 || targetIndex < 0 || targetIndex >= queuedEntries.Count)
        {
            return;
        }

        var targetEntry = queuedEntries[targetIndex];
        Downloads.Move(Downloads.IndexOf(entry), Downloads.IndexOf(targetEntry));
        LogDownloadEvent(entry, offset < 0 ? "Moved up in the download queue." : "Moved down in the download queue.");
    }

    public void ClearCompletedHistory()
    {
        foreach (var entry in Downloads.Where(download => !download.IsActive).ToArray())
        {
            RemoveDownload(entry);
        }
    }

    public Task<bool> AddNzbFilesAsync(
        IEnumerable<string> paths,
        Func<string, Task<bool>>? confirmDiskSpaceWarning = null) =>
        AddNzbFilesAsync(paths.Select(path =>
            new NzbImportFile(path, Path.GetFileName(path), TemporaryDirectory: null)),
            confirmDiskSpaceWarning);

    public async Task<bool> AddNzbFilesAsync(
        IEnumerable<NzbImportFile> imports,
        Func<string, Task<bool>>? confirmDiskSpaceWarning = null)
    {
        await _nzbImportGate.WaitAsync();
        try
        {
            return await AddNzbFilesCoreAsync(imports, confirmDiskSpaceWarning);
        }
        finally
        {
            _nzbImportGate.Release();
        }
    }

    private async Task<bool> AddNzbFilesCoreAsync(
        IEnumerable<NzbImportFile> imports,
        Func<string, Task<bool>>? confirmDiskSpaceWarning)
    {
        var files = imports.ToArray();
        if (files.Length == 0)
        {
            return false;
        }

        var unqueuedImports = files.ToList();
        var queuedStagingDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return await AddNzbFilesPreparedAsync(
                files,
                confirmDiskSpaceWarning,
                unqueuedImports,
                queuedStagingDirectories);
        }
        finally
        {
            var importsToClean = unqueuedImports
                .Where(file => !IsQueuedStagingDirectory(file.TemporaryDirectory, queuedStagingDirectories))
                .ToArray();
            try
            {
                NzbArchiveImportService.CleanupStagedFiles(importsToClean);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                MainStatus = $"Could not remove temporary files for skipped NZB imports: {exception.Message}";
                LogEvent(MainStatus);
            }
        }
    }

    private async Task<bool> AddNzbFilesPreparedAsync(
        IReadOnlyList<NzbImportFile> files,
        Func<string, Task<bool>>? confirmDiskSpaceWarning,
        List<NzbImportFile> unqueuedImports,
        HashSet<string> queuedStagingDirectories)
    {
        var acceptedFiles = new List<(NzbImportFile File, string SourcePath, string Fingerprint)>();
        var duplicateNames = new List<string>();
        var unsupportedNames = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queuedPaths = Downloads
            .Select(download => download.SourcePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        queuedPaths.UnionWith(_pendingNzbPaths);
        foreach (var file in files)
        {
            if (!string.Equals(Path.GetExtension(file.Path), ".nzb", StringComparison.OrdinalIgnoreCase))
            {
                unsupportedNames.Add(file.DisplayName);
                continue;
            }

            string sourcePath;
            try
            {
                sourcePath = Path.GetFullPath(file.Path);
            }
            catch (Exception exception) when (exception is IOException
                or ArgumentException
                or NotSupportedException)
            {
                MainStatus = $"Could not add {file.DisplayName}: {exception.Message}";
                return false;
            }

            if (queuedPaths.Contains(sourcePath) || !seenPaths.Add(sourcePath))
            {
                duplicateNames.Add(file.DisplayName);
                continue;
            }

            acceptedFiles.Add((file, sourcePath, ""));
        }

        if (acceptedFiles.Count == 0)
        {
            var messages = new List<string>();
            if (duplicateNames.Count > 0)
            {
                messages.Add(
                    $"Skipped NZB file(s) already queued or completed (same path or content): {string.Join(", ", duplicateNames)}.");
            }

            if (unsupportedNames.Count > 0)
            {
                messages.Add($"Skipped unsupported file(s): {string.Join(", ", unsupportedNames)}.");
            }

            MainStatus = messages.Count == 0 ? "No supported NZB files were selected." : string.Join(" ", messages);
            return false;
        }

        if (!Settings.HasValidatedServer)
        {
            MainStatus = GetAddNzbNotice();
            return false;
        }

        if (!Settings.TryBuildSettings(out var settings, out var error))
        {
            Settings.ReportStatus(error);
            MainStatus = BuildAddNzbValidationMessage(error);
            return false;
        }

        try
        {
            var knownFingerprints = new HashSet<string>(
                Downloads
                    .Select(download => download.SourceFingerprint)
                    .Where(fingerprint => !string.IsNullOrWhiteSpace(fingerprint)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var download in Downloads.Where(download =>
                string.IsNullOrWhiteSpace(download.SourceFingerprint)
                && File.Exists(download.SourcePath)))
            {
                var fingerprint = await NzbFingerprintService.ComputeAsync(download.SourcePath);
                download.SetSourceFingerprint(fingerprint);
                knownFingerprints.Add(fingerprint);
            }

            var fingerprintedFiles = new List<(NzbImportFile File, string SourcePath, string Fingerprint)>();
            foreach (var (file, sourcePath, _) in acceptedFiles)
            {
                var fingerprint = await NzbFingerprintService.ComputeAsync(file.Path);
                if (!knownFingerprints.Add(fingerprint))
                {
                    duplicateNames.Add(file.DisplayName);
                    continue;
                }

                fingerprintedFiles.Add((file, sourcePath, fingerprint));
            }

            acceptedFiles = fingerprintedFiles;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            MainStatus = $"Could not check the NZB file contents for duplicates: {exception.Message}";
            return false;
        }

        if (acceptedFiles.Count == 0)
        {
            MainStatus = $"Skipped NZB file(s) already queued or completed (same path or content): {string.Join(", ", duplicateNames)}.";
            return false;
        }

        MainStatus = GetAddNzbNotice();
        var reservedPaths = acceptedFiles.Select(file => file.SourcePath).ToArray();
        foreach (var sourcePath in reservedPaths)
        {
            _pendingNzbPaths.Add(sourcePath);
        }

        try
        {
            var diskSpaceWarning = await _diskSpacePreflightService.CheckAsync(
                acceptedFiles.Select(file => file.File.Path),
                settings.DownloadPath);
            if (diskSpaceWarning is not null)
            {
                if (confirmDiskSpaceWarning is null
                    || !await confirmDiskSpaceWarning(diskSpaceWarning.Warning))
                {
                    MainStatus = $"Downloads were not queued. {diskSpaceWarning.Warning}";
                    return false;
                }
            }

            Directory.CreateDirectory(settings.DownloadPath);
            if (!await Settings.SaveSettingsAsync(settings))
            {
                MainStatus = Settings.SettingsStatus;
                return false;
            }

            await _downloadRecoveryGate.WaitAsync();
            try
            {
                var queuedDownloads = new List<(
                    NzbImportFile Import,
                    string Path,
                    string DisplayName,
                    DownloadEntry Entry)>();
                foreach (var (file, sourcePath, fingerprint) in acceptedFiles)
                {
                    var entry = new DownloadEntry(
                        file.DisplayName,
                        sourcePath,
                        file.TemporaryDirectory,
                        sourceFingerprint: fingerprint);
                    entry.EnsureResumeDirectory(settings.DownloadPath);
                    queuedDownloads.Add((
                        file,
                        file.Path,
                        file.DisplayName,
                        entry));
                }

                for (var index = queuedDownloads.Count - 1; index >= 0; index--)
                {
                    Downloads.Insert(0, queuedDownloads[index].Entry);
                }

                foreach (var download in queuedDownloads)
                {
                    LogDownloadEvent(download.Entry, "Added to the download queue.");
                    if (diskSpaceWarning is not null)
                    {
                        LogDownloadEvent(
                            download.Entry,
                            $"Disk-space warning accepted: {diskSpaceWarning.Warning}");
                    }

                    download.Entry.ProgressText = "Waiting for an available download slot";
                    _queuedDownloadJobs.Add(
                        download.Entry,
                        new QueuedDownload(
                            download.Path,
                            settings,
                            Settings.Form.Password,
                            IsRetry: false));
                    unqueuedImports.Remove(download.Import);
                    if (!string.IsNullOrWhiteSpace(download.Import.TemporaryDirectory))
                    {
                        queuedStagingDirectories.Add(
                            Path.GetFullPath(download.Import.TemporaryDirectory));
                    }
                }

                StartQueuedDownloads();
            }
            finally
            {
                _downloadRecoveryGate.Release();
            }

            var statusMessages = new List<string>();
            var addNotice = GetAddNzbNotice();
            if (!string.IsNullOrWhiteSpace(addNotice))
            {
                statusMessages.Add(addNotice);
            }

            if (diskSpaceWarning is not null)
            {
                statusMessages.Add($"Warning: {diskSpaceWarning.Warning} Continuing as requested.");
            }

            if (duplicateNames.Count > 0)
            {
                statusMessages.Add(
                    $"Skipped NZB file(s) already queued or completed (same path or content): {string.Join(", ", duplicateNames)}.");
            }

            if (unsupportedNames.Count > 0)
            {
                statusMessages.Add($"Skipped unsupported file(s): {string.Join(", ", unsupportedNames)}.");
            }

            MainStatus = string.Join(" ", statusMessages);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or InvalidDataException
            or XmlException
            or COMException)
        {
            Settings.ReportStatus($"Could not start the download: {exception.Message}");
            MainStatus = Settings.SettingsStatus;
            return false;
        }
        finally
        {
            foreach (var sourcePath in reservedPaths)
            {
                _pendingNzbPaths.Remove(sourcePath);
            }
        }
    }

    private static bool IsQueuedStagingDirectory(
        string? directory,
        IReadOnlySet<string> queuedStagingDirectories)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            return queuedStagingDirectories.Contains(Path.GetFullPath(directory));
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    public async Task RetryDownloadAsync(DownloadEntry entry)
    {
        if (!Downloads.Contains(entry) || !entry.TryBeginRetry())
        {
            return;
        }

        if (!File.Exists(entry.SourcePath))
        {
            entry.SetFailureDetails("Retry could not start because the source NZB file is no longer available. Add it again to retry.");
            entry.CancelRetryPreparation();
            LogDownloadEvent(entry, "Retry could not start because the source NZB is unavailable.");
            return;
        }

        if (!Settings.HasValidatedServer)
        {
            var message = GetAddNzbNotice();
            MainStatus = message;
            Settings.ReportStatus(message);
            entry.SetFailureDetails($"Retry could not start: {message}");
            entry.CancelRetryPreparation();
            LogDownloadEvent(entry, $"Retry could not start: {message}");
            return;
        }

        if (!Settings.TryBuildSettings(out var settings, out var error))
        {
            Settings.ReportStatus(error);
            entry.SetFailureDetails($"Retry could not start: {error} Open Settings to correct the configuration.");
            entry.CancelRetryPreparation();
            LogDownloadEvent(entry, $"Retry could not start: {error}");
            return;
        }

        try
        {
            Directory.CreateDirectory(settings.DownloadPath);
            if (!await Settings.SaveSettingsAsync(settings))
            {
                entry.SetFailureDetails(Settings.SettingsStatus);
                entry.CancelRetryPreparation();
                LogDownloadEvent(entry, $"Retry could not start: {Settings.SettingsStatus}");
                return;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or COMException)
        {
            entry.SetFailureDetails(
                $"Retry could not start ({exception.GetType().Name}): {exception.Message}");
            entry.CancelRetryPreparation();
            LogDownloadEvent(entry, $"Retry could not start ({exception.GetType().Name}): {exception.Message}");
            return;
        }

        if (!Downloads.Contains(entry))
        {
            entry.CancelRetryPreparation();
            return;
        }

        entry.EnsureResumeDirectory(settings.DownloadPath);
        entry.ResetForRetry();
        entry.ProgressText = "Waiting for an available download slot";
        _queuedDownloadJobs[entry] = new QueuedDownload(
            entry.SourcePath,
            settings,
            Settings.Form.Password,
            IsRetry: true);
        StartQueuedDownloads();
    }

    private void StartQueuedDownloads()
    {
        while (!_isQueuePaused && _activeDownloadCount < _maximumSimultaneousDownloads)
        {
            var entry = Downloads.FirstOrDefault(download =>
                download.Status == "Queued" && _queuedDownloadJobs.ContainsKey(download));
            if (entry is null)
            {
                return;
            }

            var job = _queuedDownloadJobs[entry];
            _queuedDownloadJobs.Remove(entry);
            _activeDownloadCount++;
            var attempt = entry.BeginDownloadAttempt();
            entry.Status = "Downloading";
            _ = RunQueuedDownloadAsync(entry, job, attempt);
        }
    }

    private async Task RunQueuedDownloadAsync(
        DownloadEntry entry,
        QueuedDownload job,
        int attempt)
    {
        try
        {
            await RunDownloadAsync(
                job.Path,
                job.Settings,
                job.Password,
                entry,
                CreateDownloadProgress(entry, attempt),
                entry.TemporaryDirectory,
                isRetry: job.IsRetry);
        }
        finally
        {
            _activeDownloadCount--;
            StartQueuedDownloads();
        }
    }

    private IProgress<DownloadProgress> CreateDownloadProgress(DownloadEntry entry, int attempt)
    {
        var lastLoggedDownloadPhase = "";
        return new Progress<DownloadProgress>(update =>
        {
            if (!entry.IsCurrentDownloadAttempt(attempt) || entry.Status != "Downloading")
            {
                return;
            }

            entry.Progress = update.Percentage;
            entry.ProgressText = update.Status;
            if (update.Status.StartsWith("Retrying ", StringComparison.Ordinal))
            {
                lastLoggedDownloadPhase = update.Status;
            }
            else if (update.Status.StartsWith("Discarding invalid saved checkpoint", StringComparison.Ordinal))
            {
                LogDownloadEvent(entry, update.Status);
            }

            if (update.TransferredBytes is long transferredBytes)
            {
                entry.UpdateTransferMetrics(transferredBytes, update.RemainingBytesEstimate);
            }

            var phaseSeparator = update.Status.IndexOf(" - ", StringComparison.Ordinal);
            var phase = update.Status.StartsWith("Downloading ", StringComparison.Ordinal)
                && phaseSeparator > 0
                    ? update.Status[..phaseSeparator]
                    : update.Status;
            if (update.Percentage < 100
                && !string.Equals(phase, lastLoggedDownloadPhase, StringComparison.Ordinal))
            {
                LogDownloadEvent(entry, phase);
                lastLoggedDownloadPhase = phase;
            }

            if (update.UnavailableArticleCount is int unavailableArticleCount)
            {
                entry.ReportUnavailableArticles(
                    unavailableArticleCount,
                    update.UnavailableArticleDetails);
            }
        });
    }

    private string GetAddNzbNotice()
    {
        if (!Settings.HasValidatedServer)
        {
            var message = Settings.ConnectionTestSucceeded == false
                ? "The Usenet connection test failed. Correct the server settings and successfully test the connection before adding NZB files."
                : "Configure a valid Usenet server and successfully test the connection in Settings before adding NZB files.";
            if (!Par2RecoveryService.IsExecutableAvailable(Settings.Form.Par2ExecutablePath))
            {
                message += " PAR2 repair is unavailable until you configure par2.exe.";
            }

            return message;
        }

        var missingSettings = GetMissingSettings();
        if (missingSettings.Count == 0)
        {
            return "";
        }

        if (string.IsNullOrWhiteSpace(Settings.Form.ServerName))
        {
            var message = $"{MissingSettingsMessage} A Usenet server is required before downloads can be queued. Open Settings to configure it.";
            if (!Par2RecoveryService.IsExecutableAvailable(Settings.Form.Par2ExecutablePath))
            {
                message += " Without par2.exe, downloads can still run but PAR2 repair is unavailable.";
            }

            return message;
        }

        return $"{MissingSettingsMessage} NZB downloads can still be queued, but PAR2 repair will be unavailable until you configure it in Settings.";
    }

    private string BuildAddNzbValidationMessage(string error)
    {
        var missingSettings = GetMissingSettings();
        var missingSettingsMessage = missingSettings.Count == 0
            ? ""
            : $"{MissingSettingsMessage} ";
        return $"{missingSettingsMessage}Cannot add NZB files: {error} Open Settings to correct the configuration.";
    }

    private async Task RunDownloadAsync(
        string path,
        ServerSettings settings,
        string password,
        DownloadEntry entry,
        IProgress<DownloadProgress> progress,
        string? temporaryDirectory,
        bool isRetry = false)
    {
        LogDownloadEvent(entry, isRetry ? "Retry started." : "Download started.");
        try
        {
            try
            {
                var result = await _downloadService.DownloadAsync(
                    path,
                    settings,
                    password,
                    entry.EnsureResumeDirectory(settings.DownloadPath),
                    token => WaitWhilePausedOrOutsideScheduleAsync(entry, settings, token),
                    progress,
                    entry.CancellationToken,
                    retryMessage => App.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (Downloads.Contains(entry))
                        {
                            LogDownloadEvent(entry, retryMessage);
                        }
                    }));
                entry.RecordCompletedMetrics(
                    result.CompletedDataBytes,
                    result.TransferredBytes,
                    result.ElapsedSeconds);
                entry.Status = result.HasWarnings ? "Completed with warnings" : "Completed";
                entry.Progress = 100;
                entry.ProgressText = result.Summary;
                entry.SetDownloadWarnings(result.WarningsText);
                entry.RetryableSegmentCount = result.MissingSegmentCount;
                entry.OutputPaths = entry.OutputPaths
                    .Concat(result.OutputPaths)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (result.MissingSegmentCount == 0)
                {
                    CleanupResumeDirectory(entry);
                }
            }
            catch (OperationCanceledException) when (entry.CancellationToken.IsCancellationRequested)
            {
                entry.Status = "Cancelled";
                entry.ProgressText = "Cancelled by user";
            }
            catch (Exception exception) when (exception is IOException
                or SocketException
                or AuthenticationException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidDataException
                or XmlException
                or COMException)
            {
                entry.Status = "Failed";
                entry.SetFailureDetails(FormatDownloadFailure(exception, entry.ProgressText));
            }

            if (!entry.CancellationToken.IsCancellationRequested)
            {
                await TryRunPar2RecoveryAsync(entry, settings);
                if (settings.AutoExtractRar && entry.IsSuccessful)
                {
                    await TryAutoExtractRarAsync(entry, settings);
                }
            }
            else
            {
                var recoveryEntry = Downloads.FirstOrDefault(download =>
                    download != entry && !download.CancellationToken.IsCancellationRequested);
                if (recoveryEntry is not null)
                {
                    await TryRunPar2RecoveryAsync(recoveryEntry, settings);
                }
            }
        }
        finally
        {
            if (entry.Status != "Failed")
            {
                CleanupStagingDirectory(temporaryDirectory, entry);
            }

            var finalLogMessage = entry.Status switch
            {
                "Completed" => $"Download completed. {entry.ProgressText}",
                "Completed with warnings" =>
                    $"Download completed with warnings. {entry.ProgressText} {entry.WarningsText}",
                "Failed" => $"Download failed. {entry.FailureDetails}",
                "Cancelled" => "Download cancelled by user.",
                _ => $"Download ended with status '{entry.Status}'. {entry.ProgressText}"
            };
            LogDownloadEvent(entry, finalLogMessage);
            entry.CompleteDownloadAttempt();
            if (settings.ShowCompletionNotifications
                && (entry.Status is "Completed" or "Completed with warnings" or "Failed"))
            {
                var notificationError = _notificationService.ShowDownloadResult(
                    entry.Name,
                    entry.Status,
                    settings.DownloadPath);
                if (notificationError is not null)
                {
                    LogDownloadEvent(entry, notificationError);
                }
            }
        }
    }

    private static async Task WaitWhilePausedOrOutsideScheduleAsync(
        DownloadEntry entry,
        ServerSettings settings,
        CancellationToken cancellationToken)
    {
        await entry.WaitWhilePausedAsync(cancellationToken);
        if (!settings.UseDownloadSchedule)
        {
            return;
        }

        var start = TimeOnly.ParseExact(
            settings.DownloadScheduleStart,
            "HH:mm",
            System.Globalization.CultureInfo.InvariantCulture);
        var end = TimeOnly.ParseExact(
            settings.DownloadScheduleEnd,
            "HH:mm",
            System.Globalization.CultureInfo.InvariantCulture);
        await DownloadSchedule.WaitUntilAllowedAsync(
            start,
            end,
            nextStart => entry.ProgressText = $"Waiting for the download window at {nextStart:HH:mm}",
            cancellationToken);
        await entry.WaitWhilePausedAsync(cancellationToken);
    }

    private static string FormatDownloadFailure(Exception exception, string lastProgress)
    {
        var details = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            var detail = $"{current.GetType().Name}: {current.Message}";
            if (details.Count == 0 || !string.Equals(details[^1], detail, StringComparison.Ordinal))
            {
                details.Add(detail);
            }
        }

        if (!string.IsNullOrWhiteSpace(lastProgress))
        {
            details.Add($"Last reported progress: {lastProgress}");
        }

        return string.Join(Environment.NewLine, details);
    }

    private static void CleanupStagingDirectory(string? temporaryDirectory, DownloadEntry entry)
    {
        if (string.IsNullOrWhiteSpace(temporaryDirectory) || !Directory.Exists(temporaryDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            entry.AddWarning($"Temporary NZB cleanup failed: {exception.Message}");
            if (entry.Status == "Completed")
            {
                entry.Status = "Completed with warnings";
            }
        }
    }

    private void CleanupResumeDirectory(DownloadEntry entry)
    {
        var resumeDirectory = entry.ResumeDirectory;
        if (!entry.IsValidResumeDirectory(resumeDirectory)
            || string.IsNullOrWhiteSpace(resumeDirectory)
            || !Directory.Exists(resumeDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(resumeDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!entry.WarningsText.Contains("Temporary resume cleanup", StringComparison.Ordinal))
            {
                const string warning =
                    "Temporary resume cleanup was incomplete (access denied or files are in use). "
                    + "Downloaded files are intact; remove leftover data from .usenet-resume if needed.";
                entry.AddWarning(warning);
                LogDownloadEvent(entry, warning);
            }

            if (entry.Status == "Completed")
            {
                entry.Status = "Completed with warnings";
            }
        }
    }

    private async Task TryRunPar2RecoveryAsync(DownloadEntry entry, ServerSettings settings)
    {
        var previousStatus = entry.Status;
        var downloadSummary = entry.ProgressText;
        try
        {
            await _downloadRecoveryGate.WaitAsync(entry.CancellationToken);
        }
        catch (OperationCanceledException) when (entry.CancellationToken.IsCancellationRequested)
        {
            SetRecoveryCancelled(entry, previousStatus, downloadSummary);
            return;
        }

        try
        {
            if (Downloads.Any(download => download != entry && download.IsActive))
            {
                return;
            }

            var downloadHadWarnings = previousStatus == "Completed with warnings";
            if (previousStatus is "Completed" or "Completed with warnings")
            {
                entry.Status = "Checking PAR2";
            }

            var lastLoggedRecoveryStatus = "";
            var recoveryProgress = new Progress<DownloadProgress>(update =>
            {
                entry.Progress = Math.Max(entry.Progress, update.Percentage);
                entry.ProgressText = update.Status;
                if (!string.Equals(update.Status, lastLoggedRecoveryStatus, StringComparison.Ordinal))
                {
                    LogDownloadEvent(entry, update.Status);
                    lastLoggedRecoveryStatus = update.Status;
                }
            });

            Par2RecoveryResult recoveryResult;
            try
            {
                recoveryResult = await _par2RecoveryService.ProcessDirectoryAsync(
                    settings.DownloadPath,
                    entry.OutputPaths,
                    settings.Par2ExecutablePath,
                    recoveryProgress,
                    entry.CancellationToken,
                    settings.VerifiedFileRetentionDays);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or System.ComponentModel.Win32Exception
                or COMException)
            {
                recoveryResult = new Par2RecoveryResult(
                    $"PAR2 recovery could not be completed: {exception.Message} Recovery files were kept.",
                    true);
            }

            if (recoveryResult.VerifiedRecoveryFiles is { Count: > 0 } verifiedRecoveryFiles)
            {
                ScheduleVerifiedFileCleanup(
                    entry,
                    verifiedRecoveryFiles,
                    settings.DownloadPath,
                    settings.VerifiedFileRetentionDays);
            }

            if (!string.IsNullOrWhiteSpace(recoveryResult.Summary))
            {
                LogDownloadEvent(entry, recoveryResult.Summary);
                if (recoveryResult.HasWarnings)
                {
                    entry.AddWarning(recoveryResult.Summary);
                }
                else
                {
                    entry.ProgressText = string.IsNullOrWhiteSpace(downloadSummary)
                        ? recoveryResult.Summary
                        : $"{downloadSummary} {recoveryResult.Summary}";
                }
            }

            if (previousStatus is "Completed" or "Completed with warnings")
            {
                entry.Status = downloadHadWarnings || recoveryResult.HasWarnings
                    ? "Completed with warnings"
                    : "Completed";
            }

            entry.Progress = 100;
        }
        catch (OperationCanceledException) when (entry.CancellationToken.IsCancellationRequested)
        {
            SetRecoveryCancelled(entry, previousStatus, downloadSummary);
        }
        finally
        {
            _downloadRecoveryGate.Release();
        }
    }

    private async Task TryAutoExtractRarAsync(DownloadEntry entry, ServerSettings settings)
    {
        var archives = entry.OutputPaths
            .Where(path => string.Equals(
                Path.GetExtension(path),
                ".rar",
                StringComparison.OrdinalIgnoreCase))
            .Where(File.Exists)
            .GroupBy(
                RarExtractionService.ResolveFirstVolumePath,
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        if (archives.Length == 0)
        {
            return;
        }

        var previousStatus = entry.Status;
        var previousProgressText = entry.ProgressText;
        var hadWarnings = entry.HasWarnings || previousStatus == "Completed with warnings";
        var allArchivesExtracted = true;
        var extractionFailures = new List<string>();
        entry.Status = "Extracting";
        foreach (var archivePath in archives)
        {
            var archiveName = Path.GetFileName(archivePath);
            LogDownloadEvent(entry, $"Automatic RAR extraction started: {archiveName}");
            try
            {
                var extraction = await _rarExtractionService.TryExtractAsync(
                    archivePath,
                    Path.GetFileNameWithoutExtension(entry.Name),
                    Settings.GetArchivePasswords(),
                    entry.CancellationToken,
                    new Progress<string>(status => entry.ProgressText = $"{archiveName}: {status}"));
                if (extraction.OutputDirectory is { } outputDirectory)
                {
                    entry.AddExtractedDirectory(outputDirectory);
                    LogDownloadEvent(
                        entry,
                        $"Automatic RAR extraction completed: {archiveName} to {Path.GetFileName(outputDirectory)}");
                }

                if (!string.IsNullOrWhiteSpace(extraction.FailureReason))
                {
                    extractionFailures.Add($"{archiveName}: {extraction.FailureReason}");
                }

                if (extraction.OutputDirectory is null || !string.IsNullOrWhiteSpace(extraction.FailureReason))
                {
                    allArchivesExtracted = false;
                }

                entry.CancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(extraction.FailureReason))
                {
                    hadWarnings = true;
                    entry.AddWarning($"RAR extraction issue for {archiveName}: {extraction.FailureReason}");
                    LogDownloadEvent(entry, $"Automatic RAR extraction warning for {archiveName}.");
                }
            }
            catch (OperationCanceledException) when (entry.CancellationToken.IsCancellationRequested)
            {
                entry.Status = "Cancelled";
                allArchivesExtracted = false;
                entry.ProgressText = "Extraction cancelled; downloaded archives were kept.";
                LogDownloadEvent(entry, "Automatic RAR extraction cancelled; downloaded archives were kept.");
                return;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException
                or NotSupportedException
                or COMException)
            {
                hadWarnings = true;
                allArchivesExtracted = false;
                extractionFailures.Add($"{archiveName}: {exception.Message}");
                entry.AddWarning($"RAR extraction failed for {archiveName}: {exception.Message}");
                LogDownloadEvent(entry, $"Automatic RAR extraction failed for {archiveName}: {exception.Message}");
            }
        }

        entry.Status = hadWarnings ? "Completed with warnings" : "Completed";
        entry.Progress = 100;
        entry.ProgressText = hadWarnings
            ? $"{previousProgressText} RAR extraction finished with warnings."
            : $"{previousProgressText} RAR archives extracted.";
        entry.SetExtractionFailure(string.Join(Environment.NewLine, extractionFailures));
        if (allArchivesExtracted && settings.VerifiedFileRetentionDays > 0)
        {
            ScheduleVerifiedFileCleanup(
                entry,
                entry.OutputPaths.Where(IsRarArchiveFile),
                settings.DownloadPath,
                settings.VerifiedFileRetentionDays);
        }
    }

    private static void SetRecoveryCancelled(
        DownloadEntry entry,
        string previousStatus,
        string downloadSummary)
    {
        if (previousStatus == "Failed")
        {
            entry.Status = previousStatus;
            entry.ProgressText = $"{downloadSummary} PAR2 recovery was cancelled; files were kept.";
        }
        else
        {
            entry.Status = "Cancelled";
            entry.ProgressText = "Cancelled by user; PAR2 files were kept.";
        }
    }
}
