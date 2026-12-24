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
    private readonly SemaphoreSlim _downloadRecoveryGate = new(1, 1);
    private readonly HashSet<string> _pendingNzbPaths = new(StringComparer.OrdinalIgnoreCase);
    public void NotifyAddNzbAttempt() => MainStatus = GetAddNzbNotice();

    public bool IsNzbAlreadyQueued(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return _pendingNzbPaths.Contains(fullPath)
            || Downloads.Any(download =>
                string.Equals(download.SourcePath, fullPath, StringComparison.OrdinalIgnoreCase));
    }

    public void RemoveDownload(DownloadEntry entry)
    {
        if (Downloads.Remove(entry))
        {
            CleanupStagingDirectory(entry.TemporaryDirectory, entry);
        }
    }

    public Task<bool> AddNzbFilesAsync(IEnumerable<string> paths) =>
        AddNzbFilesAsync(paths.Select(path =>
            new NzbImportFile(path, Path.GetFileName(path), TemporaryDirectory: null)));

    public async Task<bool> AddNzbFilesAsync(IEnumerable<NzbImportFile> imports)
    {
        var files = imports.ToArray();
        if (files.Length == 0)
        {
            return false;
        }

        var acceptedFiles = new List<(NzbImportFile File, string SourcePath)>();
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

            acceptedFiles.Add((file, sourcePath));
        }

        if (acceptedFiles.Count == 0)
        {
            var messages = new List<string>();
            if (duplicateNames.Count > 0)
            {
                messages.Add($"Skipped NZB file(s) already queued or completed: {string.Join(", ", duplicateNames)}.");
            }

            if (unsupportedNames.Count > 0)
            {
                messages.Add($"Skipped unsupported file(s): {string.Join(", ", unsupportedNames)}.");
            }

            MainStatus = messages.Count == 0 ? "No supported NZB files were selected." : string.Join(" ", messages);
            return false;
        }

        if (!Settings.TryBuildSettings(out var settings, out var error))
        {
            Settings.ReportStatus(error);
            MainStatus = BuildAddNzbValidationMessage(error);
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
                    string Path,
                    string DisplayName,
                    DownloadEntry Entry)>();
                foreach (var (file, sourcePath) in acceptedFiles)
                {
                    var entry = new DownloadEntry(file.DisplayName, sourcePath, file.TemporaryDirectory);
                    queuedDownloads.Add((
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
                    download.Entry.Status = "Downloading";
                    var attempt = download.Entry.BeginDownloadAttempt();
                    _ = RunDownloadAsync(
                        download.Path,
                        settings,
                        Settings.Form.Password,
                        download.Entry,
                        CreateDownloadProgress(download.Entry, attempt),
                        download.Entry.TemporaryDirectory);
                }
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

            if (duplicateNames.Count > 0)
            {
                statusMessages.Add(
                    $"Skipped NZB file(s) already queued or completed: {string.Join(", ", duplicateNames)}.");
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

        entry.ResetForRetry();
        entry.Status = "Downloading";
        var attempt = entry.BeginDownloadAttempt();
        _ = RunDownloadAsync(
            entry.SourcePath,
            settings,
            Settings.Form.Password,
            entry,
            CreateDownloadProgress(entry, attempt),
            entry.TemporaryDirectory,
            isRetry: true);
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
                    progress,
                    entry.CancellationToken);
                entry.Status = result.HasWarnings ? "Completed with warnings" : "Completed";
                entry.Progress = 100;
                entry.ProgressText = result.Summary;
                entry.SetDownloadWarnings(result.WarningsText);
                entry.OutputPaths = result.OutputPaths;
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
        }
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
                    entry.CancellationToken);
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
