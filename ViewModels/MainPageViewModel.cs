using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.ViewModels;

public partial class MainPageViewModel : ObservableObject
{
    private const int MaximumLogEntries = 500;
    private static readonly Version CurrentVersion = GetAppVersionNumber();
    private readonly NzbDownloadService _downloadService = new();
    private readonly DownloadHistoryStore _downloadHistoryStore = new();
    private readonly DiagnosticsExportService _diagnosticsExportService = new();
    private readonly VerifiedFileRetentionService _verifiedFileRetentionService = new();
    private readonly AbandonedDataCleanupService _abandonedDataCleanupService = new();
    private readonly RelatedDownloadFilesService _relatedDownloadFilesService = new();
    private readonly GitHubReleaseService _releaseService = new();
    private DispatcherQueueTimer? _historySaveTimer;
    private DispatcherQueueTimer? _retentionCleanupTimer;
    private bool _isRestoringDownloadHistory;
    private bool _downloadHistoryIsDirty;
    private bool _historySaveErrorReported;
    private bool _downloadHistoryLoaded;
    private bool _isAbandonedDataCleanupRunning;
    private bool _autoCleanupAbandonedData;
    private int _abandonedDataRetentionDays = 30;
    private int _verifiedFileRetentionDays;

    public ObservableCollection<DownloadEntry> Downloads { get; } = [];
    public bool HasDownloads => Downloads.Count > 0;
    public bool HasHistoryToClear => Downloads.Any(download => !download.IsActive);
    public ObservableCollection<string> LogEntries { get; } = [];
    public bool HasLogEntries => LogEntries.Count > 0;
    public string AppVersion { get; } = $"v{CurrentVersion}";
    public SettingsViewModel Settings { get; }
    public int VerifiedFileRetentionDays => _verifiedFileRetentionDays;
    public string AggregateStatsText
    {
        get
        {
            var completedBytes = Downloads.Aggregate(
                0L,
                static (total, entry) => total > long.MaxValue - entry.CompletedDataBytes
                    ? long.MaxValue
                    : total + entry.CompletedDataBytes);
            var transferredBytes = Downloads.Aggregate(
                0L,
                static (total, entry) => total > long.MaxValue - entry.CompletedTransferBytes
                    ? long.MaxValue
                    : total + entry.CompletedTransferBytes);
            var elapsedSeconds = Downloads.Sum(entry => entry.CompletedElapsedSeconds);
            var averageSpeed = elapsedSeconds > 0 && double.IsFinite(elapsedSeconds)
                ? FormatDataSize(transferredBytes / elapsedSeconds) + "/s"
                : "—";
            var testCount = Settings.ConnectionTestCount;
            var successfulTests = Math.Clamp(Settings.SuccessfulConnectionTestCount, 0, testCount);
            var availability = testCount == 0
                ? "not tested"
                : $"{successfulTests}/{testCount} tests ({100d * successfulTests / testCount:0}%)";
            return $"Completed data: {FormatDataSize(completedBytes)}  |  Average speed: {averageSpeed}  |  Server availability: {availability}";
        }
    }

    private string _mainStatus = "";
    public string MainStatus
    {
        get => _mainStatus;
        set
        {
            if (SetProperty(ref _mainStatus, value))
            {
                OnPropertyChanged(nameof(HasMainStatus));
            }
        }
    }

    public bool HasMainStatus => !string.IsNullOrWhiteSpace(MainStatus);

    public void ReportMainStatus(string message) => MainStatus = message;

    public void ClearMainStatus() => MainStatus = "";

    private static Version GetAppVersionNumber()
    {
        var version = typeof(MainPageViewModel).Assembly.GetName().Version
            ?? throw new InvalidOperationException("The application assembly version is not defined.");
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    private bool _hasUpdate;
    public bool HasUpdate
    {
        get => _hasUpdate;
        private set => SetProperty(ref _hasUpdate, value);
    }

    private string _updateLinkText = "";
    public string UpdateLinkText
    {
        get => _updateLinkText;
        private set => SetProperty(ref _updateLinkText, value);
    }

    private GitHubRelease? _availableUpdate;
    public GitHubRelease? AvailableUpdate
    {
        get => _availableUpdate;
        private set => SetProperty(ref _availableUpdate, value);
    }

    public string MissingSettingsMessage
    {
        get
        {
            var missingSettings = GetMissingSettings();
            return missingSettings.Count == 0
                ? ""
                : $"Missing settings: {string.Join(", ", missingSettings)}.";
        }
    }

    public bool HasMissingSettings => GetMissingSettings().Count > 0;

    public bool HasValidatedServer => Settings.HasValidatedServer;

    public bool IsEmptyQueueServerInvalid => !HasValidatedServer;

    public string EmptyQueueHeader => HasValidatedServer
        ? "No downloads queued"
        : "Setting Missing : Valid Usenet server";

    public bool ShouldShowEmptyQueueSettingsButton => !HasValidatedServer || HasMissingSettings;

    public string EmptyQueueInstructions
    {
        get
        {
            var par2Unavailable = !Par2RecoveryService.IsExecutableAvailable(Settings.Form.Par2ExecutablePath);
            if (!HasValidatedServer)
            {
                var instructions = Settings.ConnectionTestSucceeded == false
                    ? "Connection failed. Fix the server settings and test again before adding NZBs."
                    : "Test a Usenet server in Settings before adding NZBs.";
                return par2Unavailable
                    ? $"{instructions}{Environment.NewLine}PAR2 repair is unavailable until you configure par2.exe."
                    : instructions;
            }

            if (par2Unavailable)
            {
                return "PAR2 repair is unavailable until you configure par2.exe; downloads can still be added.";
            }

            return "Drop NZB files here, or choose Add NZB to browse.";
        }
    }

    public MainPageViewModel()
    {
        Settings = new SettingsViewModel(
            ApplySettings,
            LogEvent,
            new SettingsStore());
        Settings.PropertyChanged += OnSettingsViewModelPropertyChanged;
        Settings.Form.PropertyChanged += OnSettingsFormPropertyChanged;
        Downloads.CollectionChanged += OnDownloadsCollectionChanged;
        LogEntries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasLogEntries));
    }

    public async Task LoadAsync()
    {
        await Settings.LoadAsync();
        InitializeDownloadHistoryTimer();
        await RestoreDownloadHistoryAsync();
        await RunAbandonedDataCleanupAsync();
        RunRetentionCleanup();
        InitializeRetentionCleanupTimer();
    }

    private void InitializeRetentionCleanupTimer()
    {
        if (_retentionCleanupTimer is not null)
        {
            return;
        }

        _retentionCleanupTimer = App.DispatcherQueue.CreateTimer();
        _retentionCleanupTimer.Interval = TimeSpan.FromHours(1);
        _retentionCleanupTimer.IsRepeating = true;
        _retentionCleanupTimer.Tick += (_, _) =>
        {
            RunRetentionCleanup();
            _ = RunAbandonedDataCleanupAsync();
        };
        _retentionCleanupTimer.Start();
    }

    private void RunRetentionCleanup()
    {
        try
        {
            var result = _verifiedFileRetentionService.CleanupDue(DateTimeOffset.Now);
            if (result.RemovedPaths.Count > 0)
            {
                var removedPaths = result.RemovedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in Downloads)
                {
                    entry.OutputPaths = entry.OutputPaths
                        .Where(path => !removedPaths.Contains(path))
                        .ToArray();
                }
                LogEvent($"Verified-file retention removed {result.RemovedFileCount:N0} file(s).");
            }

            foreach (var warning in result.Warnings)
            {
                LogEvent($"Verified-file retention: {warning}");
            }

            if (result.Warnings.Count > 0)
            {
                MainStatus = $"Verified-file cleanup needs attention: {result.Warnings[0]}";
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidDataException)
        {
            MainStatus = $"Could not run verified-file cleanup: {exception.Message}";
            LogEvent(MainStatus);
        }
    }

    public Task<AbandonedDataPreview> PreviewAbandonedDataCleanupAsync(int minimumAgeDays)
    {
        var downloadRoot = Settings.Form.DownloadPath;
        var protectedPaths = GetTrackedTemporaryAndResumePaths();
        return Task.Run(() => _abandonedDataCleanupService.Preview(
            downloadRoot,
            protectedPaths,
            minimumAgeDays,
            DateTimeOffset.Now));
    }

    public async Task<AbandonedDataCleanupResult> CleanupAbandonedDataAsync(
        int minimumAgeDays,
        IEnumerable<string> selectedPaths)
    {
        ArgumentNullException.ThrowIfNull(selectedPaths);
        var downloadRoot = Settings.Form.DownloadPath;
        var protectedPaths = GetTrackedTemporaryAndResumePaths();
        var selected = selectedPaths.ToArray();
        var result = await Task.Run(() => _abandonedDataCleanupService.Cleanup(
            downloadRoot,
            protectedPaths,
            minimumAgeDays,
            DateTimeOffset.Now,
            selected));

        if (result.RemovedPaths.Count > 0)
        {
            LogEvent($"Removed {result.RemovedPaths.Count:N0} abandoned temporary or resume folder(s).");
        }

        foreach (var warning in result.Warnings)
        {
            LogEvent($"Abandoned-data cleanup: {warning}");
        }

        MainStatus = result.Warnings.Count > 0
            ? $"Abandoned-data cleanup needs attention: {result.Warnings[0]}"
            : result.RemovedPaths.Count > 0
                ? $"Removed {result.RemovedPaths.Count:N0} abandoned temporary or resume folder(s)."
                : "No previewed abandoned folders were removed; they may have changed or become active.";
        return result;
    }

    private async Task RunAbandonedDataCleanupAsync()
    {
        if (!_downloadHistoryLoaded
            || !_autoCleanupAbandonedData
            || _isAbandonedDataCleanupRunning)
        {
            return;
        }

        _isAbandonedDataCleanupRunning = true;
        var downloadRoot = Settings.Form.DownloadPath;
        var protectedPaths = GetTrackedTemporaryAndResumePaths();
        try
        {
            var result = await Task.Run(() => _abandonedDataCleanupService.Cleanup(
                downloadRoot,
                protectedPaths,
                _abandonedDataRetentionDays,
                DateTimeOffset.Now));
            if (result.RemovedPaths.Count > 0)
            {
                LogEvent($"Automatically removed {result.RemovedPaths.Count:N0} abandoned temporary or resume folder(s) older than {_abandonedDataRetentionDays:N0} day(s).");
            }

            foreach (var warning in result.Warnings)
            {
                LogEvent($"Abandoned-data cleanup: {warning}");
            }

            if (result.Warnings.Count > 0)
            {
                MainStatus = $"Abandoned-data cleanup needs attention: {result.Warnings[0]}";
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            MainStatus = $"Could not run abandoned-data cleanup: {exception.Message}";
            LogEvent(MainStatus);
        }
        finally
        {
            _isAbandonedDataCleanupRunning = false;
        }
    }

    private string[] GetTrackedTemporaryAndResumePaths() =>
        Downloads.SelectMany(entry => new[] { entry.TemporaryDirectory, entry.ResumeDirectory })
            .OfType<string>()
            .ToArray();

    public void ScheduleVerifiedFileCleanup(
        DownloadEntry entry,
        IEnumerable<string> filePaths,
        string downloadRoot,
        int retentionDays)
    {
        if (retentionDays <= 0)
        {
            return;
        }

        try
        {
            var result = _verifiedFileRetentionService.Schedule(
                filePaths,
                downloadRoot,
                retentionDays,
                DateTimeOffset.Now);
            if (result.ScheduledFileCount > 0)
            {
                LogDownloadEvent(
                    entry,
                    $"{result.ScheduledFileCount:N0} verified file(s) will be removed after {retentionDays:N0} day(s).");
            }

            foreach (var warning in result.Warnings)
            {
                LogDownloadEvent(entry, $"Verified-file retention: {warning}");
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidDataException
            or ArgumentException
            or NotSupportedException)
        {
            var message = $"Could not schedule verified-file cleanup: {exception.Message}";
            LogDownloadEvent(entry, message);
            ReportMainStatus(message);
        }
    }

    private static string FormatDataSize(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        var value = Math.Max(0, bytes);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value.ToString("0.0", CultureInfo.CurrentCulture)} {units[unitIndex]}";
    }

    private void InitializeDownloadHistoryTimer()
    {
        if (_historySaveTimer is not null)
        {
            return;
        }

        _historySaveTimer = App.DispatcherQueue.CreateTimer();
        _historySaveTimer.Interval = TimeSpan.FromSeconds(2);
        _historySaveTimer.IsRepeating = false;
        _historySaveTimer.Tick += OnDownloadHistorySaveTimerTick;
        if (_downloadHistoryIsDirty)
        {
            _historySaveTimer.Start();
        }
    }

    private async Task RestoreDownloadHistoryAsync()
    {
        IReadOnlyList<DownloadHistoryItem> history;
        try
        {
            history = await _downloadHistoryStore.LoadAsync();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            MainStatus = $"Could not load download history: {exception.Message}";
            LogEvent(MainStatus);
            return;
        }

        _downloadHistoryLoaded = true;
        _isRestoringDownloadHistory = true;
        var interruptedDownloads = new List<DownloadEntry>();
        try
        {
            foreach (var item in history)
            {
                var entry = DownloadEntry.Restore(item);
                Downloads.Add(entry);
                if (item.Status is "Queued" or "Downloading" or "Checking PAR2" or "Extracting")
                {
                    interruptedDownloads.Add(entry);
                }
            }
        }
        finally
        {
            _isRestoringDownloadHistory = false;
        }

        if (history.Any(item => item.Status is "Queued" or "Downloading" or "Checking PAR2" or "Extracting"))
        {
            MarkDownloadHistoryDirty();
        }

        if (interruptedDownloads.Count > 0)
        {
            RecoverInterruptedDownloads(interruptedDownloads);
        }
    }

    private void RecoverInterruptedDownloads(IReadOnlyList<DownloadEntry> interruptedDownloads)
    {
        if (!Settings.Form.AutoResumeInterruptedDownloads)
        {
            MainStatus = $"{interruptedDownloads.Count:N0} interrupted download(s) are available to retry.";
            return;
        }

        if (!Settings.HasValidatedServer)
        {
            MainStatus =
                $"{interruptedDownloads.Count:N0} interrupted download(s) were not resumed because the Usenet server did not pass its startup connection test.";
            return;
        }

        if (!Settings.TryBuildSettings(out var settings, out var error))
        {
            Settings.ReportStatus(error);
            MainStatus = $"Interrupted downloads were not resumed: {error}";
            return;
        }

        var queuedCount = 0;
        foreach (var entry in interruptedDownloads)
        {
            if (!File.Exists(entry.SourcePath))
            {
                entry.SetFailureDetails(
                    "The original NZB file is no longer available. Select the NZB again to retry this download.");
                LogDownloadEvent(entry, "Automatic resume skipped because the original NZB file is unavailable.");
                continue;
            }

            entry.EnsureResumeDirectory(settings.DownloadPath);
            entry.ResetForRetry();
            entry.ProgressText = "Resuming after app restart";
            LogDownloadEvent(entry, "Automatically resumed after the app restarted.");
            _queuedDownloadJobs.Add(
                entry,
                new QueuedDownload(
                    entry.SourcePath,
                    settings,
                    Settings.Form.Password,
                    IsRetry: true));
            queuedCount++;
        }

        if (queuedCount == 0)
        {
            MainStatus = "Interrupted downloads could not be resumed because their original NZB files are unavailable.";
            return;
        }

        MainStatus = $"Resuming {queuedCount:N0} interrupted download(s).";
        StartQueuedDownloads();
    }

    private void OnDownloadsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasDownloads));
        OnPropertyChanged(nameof(HasHistoryToClear));
        OnPropertyChanged(nameof(CanPauseQueue));
        OnPropertyChanged(nameof(CanResumeQueue));
        OnPropertyChanged(nameof(AggregateStatsText));
        if (e.OldItems is not null)
        {
            foreach (var entry in e.OldItems.OfType<DownloadEntry>())
            {
                entry.PropertyChanged -= OnDownloadEntryPropertyChanged;
                entry.LogEntries.CollectionChanged -= OnDownloadLogEntriesCollectionChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (var entry in e.NewItems.OfType<DownloadEntry>())
            {
                entry.PropertyChanged += OnDownloadEntryPropertyChanged;
                entry.LogEntries.CollectionChanged += OnDownloadLogEntriesCollectionChanged;
            }
        }

        MarkDownloadHistoryDirty();
    }

    private void OnDownloadEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasHistoryToClear));
        OnPropertyChanged(nameof(CanPauseQueue));
        OnPropertyChanged(nameof(CanResumeQueue));
        if (e.PropertyName is nameof(DownloadEntry.CompletedDataBytes)
            or nameof(DownloadEntry.CompletedElapsedSeconds)
            or nameof(DownloadEntry.CompletedTransferBytes))
        {
            OnPropertyChanged(nameof(AggregateStatsText));
        }

        MarkDownloadHistoryDirty();
    }

    private void OnDownloadLogEntriesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        MarkDownloadHistoryDirty();

    private void MarkDownloadHistoryDirty()
    {
        if (_isRestoringDownloadHistory)
        {
            return;
        }

        _downloadHistoryIsDirty = true;
        if (_historySaveTimer is { IsRunning: false })
        {
            _historySaveTimer.Start();
        }
    }

    private void OnDownloadHistorySaveTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        SaveDownloadHistory();
    }

    public void SaveDownloadHistory()
    {
        _historySaveTimer?.Stop();
        if (!_downloadHistoryIsDirty)
        {
            return;
        }

        try
        {
            _downloadHistoryStore.Save(Downloads.Select(entry => entry.ToHistoryItem()).ToArray());
            _downloadHistoryIsDirty = false;
            _historySaveErrorReported = false;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            if (!_historySaveErrorReported)
            {
                _historySaveErrorReported = true;
                MainStatus = $"Could not save download history: {exception.Message}";
                LogEvent(MainStatus);
            }
        }
    }

    private void OnSettingsFormPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsForm.ServerName)
            or nameof(SettingsForm.Par2ExecutablePath))
        {
            OnPropertyChanged(nameof(MissingSettingsMessage));
            OnPropertyChanged(nameof(HasMissingSettings));
            OnPropertyChanged(nameof(EmptyQueueInstructions));
            OnPropertyChanged(nameof(ShouldShowEmptyQueueSettingsButton));
        }
    }

    private void OnSettingsViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.ConnectionTestCount)
            or nameof(SettingsViewModel.SuccessfulConnectionTestCount))
        {
            OnPropertyChanged(nameof(AggregateStatsText));
        }

        if (e.PropertyName == nameof(SettingsViewModel.HasValidatedServer))
        {
            OnPropertyChanged(nameof(HasValidatedServer));
            OnPropertyChanged(nameof(IsEmptyQueueServerInvalid));
            OnPropertyChanged(nameof(EmptyQueueHeader));
            OnPropertyChanged(nameof(EmptyQueueInstructions));
            OnPropertyChanged(nameof(ShouldShowEmptyQueueSettingsButton));
        }
    }

    internal static bool IsRarArchiveFile(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return extension.Length == 4
            && extension[1] is 'r' or 'R'
            && char.IsAsciiDigit(extension[2])
            && char.IsAsciiDigit(extension[3]);
    }

    private List<string> GetMissingSettings()
    {
        var missingSettings = new List<string>();
        if (string.IsNullOrWhiteSpace(Settings.Form.ServerName))
        {
            missingSettings.Add("Usenet server");
        }

        if (!Par2RecoveryService.IsExecutableAvailable(Settings.Form.Par2ExecutablePath))
        {
            missingSettings.Add("PAR2 executable");
        }

        return missingSettings;
    }

    public void LogEvent(string message)
    {
        var singleLineMessage = message.ReplaceLineEndings(" ").Trim();
        var entry = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}  {singleLineMessage}";
        if (entry.Length > 300)
        {
            entry = string.Concat(entry.AsSpan(0, 297), "...");
        }

        LogEntries.Insert(0, entry);
        if (LogEntries.Count > MaximumLogEntries)
        {
            LogEntries.RemoveAt(LogEntries.Count - 1);
        }
    }

    public void LogDownloadEvent(DownloadEntry entry, string message)
    {
        entry.AddLog(message);
        LogEvent($"{entry.Name}: {message}");
        MarkDownloadHistoryDirty();
    }

    public void ClearLog() => LogEntries.Clear();

    public async Task<RelatedFileRemovalResult> RemoveRelatedFilesAsync(DownloadEntry entry)
    {
        if (!Downloads.Contains(entry) || !entry.HasExtractionFailure)
        {
            throw new InvalidOperationException("Related files can only be removed from a download with an RAR extraction failure.");
        }

        var directories = entry.ExtractedDirectories.ToList();
        if (entry.IsValidResumeDirectory(entry.ResumeDirectory))
        {
            directories.Add(entry.ResumeDirectory!);
        }

        var result = await Task.Run(() => _relatedDownloadFilesService.Remove(
            Settings.Form.DownloadPath,
            entry.OutputPaths.ToArray(),
            directories));
        var removedFiles = result.RemovedFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        entry.OutputPaths = entry.OutputPaths
            .Where(path => !removedFiles.Contains(path))
            .ToArray();
        entry.RemoveExtractedDirectories(result.RemovedDirectories);
        entry.ClearResumeDirectoryIfRemoved(result.RemovedDirectories);

        var removedCount = result.RemovedFiles.Count + result.RemovedDirectories.Count;
        if (removedCount > 0)
        {
            LogDownloadEvent(entry, $"Removed {removedCount:N0} related file(s) and folder(s) after the RAR extraction failure.");
        }

        foreach (var warning in result.Warnings)
        {
            LogDownloadEvent(entry, $"Could not remove a related file: {warning}");
        }

        MainStatus = result.Warnings.Count > 0
            ? $"Some related files could not be removed: {result.Warnings[0]}"
            : removedCount > 0
                ? $"Removed {removedCount:N0} related file(s) and folder(s)."
                : "No related files remained to remove.";
        return result;
    }

    public Task ExportDiagnosticsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var settingsAreValid = Settings.TryBuildSettings(out _, out var settingsValidationMessage);
        var sensitiveValues = new List<string>
        {
            Settings.Form.ServerName,
            Settings.Form.Username,
            Settings.Form.Password,
            Settings.Form.DownloadPath,
            Settings.Form.Par2ExecutablePath,
            Environment.UserName,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        sensitiveValues.AddRange(Settings.GetArchivePasswords());

        var diagnosticDownloads = Downloads.Select(entry =>
        {
            sensitiveValues.Add(entry.Name);
            sensitiveValues.Add(entry.SourcePath);
            sensitiveValues.Add(entry.TemporaryDirectory ?? "");
            sensitiveValues.Add(entry.ResumeDirectory ?? "");
            sensitiveValues.AddRange(entry.OutputPaths);
            sensitiveValues.AddRange(entry.ExtractedDirectories);
            return new DiagnosticsDownload(
                entry.Status,
                entry.Progress,
                entry.ProgressText,
                entry.FailureDetails,
                entry.WarningsText,
                entry.MetricsText,
                entry.LogEntries.ToArray());
        }).ToArray();

        var snapshot = new DiagnosticsExportSnapshot(
            AppVersion,
            Environment.OSVersion.ToString(),
            RuntimeInformation.ProcessArchitecture.ToString(),
            !string.IsNullOrWhiteSpace(Settings.Form.ServerName),
            Settings.ConnectionTestCount,
            Settings.SuccessfulConnectionTestCount,
            settingsAreValid,
            settingsAreValid ? "Current settings are valid." : settingsValidationMessage,
            Settings.ConnectionTestSucceeded,
            Settings.ConnectionTestMessage,
            Settings.ConnectionTestDetails,
            Settings.SettingsStatus,
            LogEntries.Reverse().ToArray(),
            diagnosticDownloads,
            sensitiveValues);
        return _diagnosticsExportService.ExportAsync(destinationPath, snapshot, cancellationToken);
    }

    public string GetLogText() => string.Join(
        Environment.NewLine,
        LogEntries.Reverse());
}
