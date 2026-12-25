using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UsenetDownloader.Models;

public partial class DownloadEntry : ObservableObject
{
    private const int MaximumLogEntries = 200;
    private const int MaximumLogEntryLength = 500;
    private CancellationTokenSource _cancellation = new();
    private readonly object _pauseLock = new();
    private TaskCompletionSource? _resumeSignal;
    private DateTimeOffset? _downloadStartedAt;
    private long _attemptTransferredBytes;
    private long? _remainingBytesEstimate;
    private int _retryableSegmentCount;

    public DownloadEntry(
        string name,
        string sourcePath,
        string? temporaryDirectory = null,
        Guid? id = null,
        string? resumeDirectory = null,
        string? sourceFingerprint = null)
    {
        Name = name;
        SourcePath = sourcePath;
        TemporaryDirectory = temporaryDirectory;
        Id = id is { } restoredId && restoredId != Guid.Empty ? restoredId : Guid.NewGuid();
        ResumeDirectory = resumeDirectory;
        SourceFingerprint = NormalizeFingerprint(sourceFingerprint);
    }

    private IReadOnlyList<string> _extractedDirectories = Array.Empty<string>();
    public IReadOnlyList<string> ExtractedDirectories
    {
        get => _extractedDirectories;
        private set
        {
            if (SetProperty(ref _extractedDirectories, value))
            {
                OnPropertyChanged(nameof(CanRun));
                OnPropertyChanged(nameof(CanRemoveRelatedFiles));
            }
        }
    }

    public Guid Id { get; }

    public string Name { get; }

    public string SourcePath { get; }

    public string? TemporaryDirectory { get; }

    public string? ResumeDirectory { get; private set; }

    public string SourceFingerprint { get; private set; }

    public ObservableCollection<string> LogEntries { get; } = [];

    private double _progress;
    public double Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    private string _status = "Queued";
    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsSuccessful));
                OnPropertyChanged(nameof(HasFailed));
                OnPropertyChanged(nameof(IsCancelled));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(CanPause));
                OnPropertyChanged(nameof(CanResume));
                OnPropertyChanged(nameof(CanReorder));
                OnPropertyChanged(nameof(DisplayStatus));
            }
        }
    }

    private string _progressText = "Waiting";
    public string ProgressText
    {
        get => _progressText;
        set => SetProperty(ref _progressText, value);
    }

    private string _failureDetails = "";
    public string FailureDetails
    {
        get => _failureDetails;
        private set => SetProperty(ref _failureDetails, value);
    }

    private string _extractionFailureDetails = "";
    public string ExtractionFailureDetails
    {
        get => _extractionFailureDetails;
        private set
        {
            if (SetProperty(ref _extractionFailureDetails, value))
            {
                OnPropertyChanged(nameof(HasExtractionFailure));
                OnPropertyChanged(nameof(CanRemoveRelatedFiles));
            }
        }
    }

    public bool HasExtractionFailure => !string.IsNullOrWhiteSpace(ExtractionFailureDetails);

    public bool CanRemoveRelatedFiles =>
        HasExtractionFailure
        && (OutputPaths.Count > 0
            || ExtractedDirectories.Count > 0
            || IsValidResumeDirectory(ResumeDirectory));

    private string _warningsText = "";
    public string WarningsText
    {
        get => _warningsText;
        private set
        {
            if (SetProperty(ref _warningsText, value))
            {
                OnPropertyChanged(nameof(HasWarnings));
            }
        }
    }

    private IReadOnlyList<string> _outputPaths = Array.Empty<string>();
    public IReadOnlyList<string> OutputPaths
    {
        get => _outputPaths;
        set
        {
            if (SetProperty(ref _outputPaths, value))
            {
                OnPropertyChanged(nameof(CanRun));
                OnPropertyChanged(nameof(CanRemoveRelatedFiles));
            }
        }
    }

    public bool IsActive => Status is "Queued" or "Downloading" or "Checking PAR2" or "Extracting";

    public bool IsSuccessful => Status is "Completed" or "Completed with warnings";

    public bool HasFailed => Status == "Failed";

    public bool IsCancelled => Status == "Cancelled";

    public bool IsPaused
    {
        get
        {
            lock (_pauseLock)
            {
                return _resumeSignal is not null;
            }
        }
    }

    public bool CanPause => Status == "Downloading" && !IsPaused;

    public bool CanResume => Status == "Downloading" && IsPaused;

    public bool CanReorder => Status == "Queued";

    public string DisplayStatus => IsPaused ? "Paused" : Status;

    public bool HasWarnings => !string.IsNullOrWhiteSpace(WarningsText);

    public int RetryableSegmentCount
    {
        get => _retryableSegmentCount;
        set
        {
            if (SetProperty(ref _retryableSegmentCount, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(CanRetry));
            }
        }
    }

    private string _metricsText = "";
    public string MetricsText
    {
        get => _metricsText;
        private set
        {
            if (SetProperty(ref _metricsText, value))
            {
                OnPropertyChanged(nameof(HasMetrics));
            }
        }
    }

    public bool HasMetrics => !string.IsNullOrWhiteSpace(MetricsText);

    private long _completedDataBytes;
    public long CompletedDataBytes
    {
        get => _completedDataBytes;
        private set => SetProperty(ref _completedDataBytes, Math.Max(0, value));
    }

    private double _completedElapsedSeconds;
    public double CompletedElapsedSeconds
    {
        get => _completedElapsedSeconds;
        private set => SetProperty(
            ref _completedElapsedSeconds,
            double.IsFinite(value) ? Math.Max(0, value) : 0);
    }

    private long _completedTransferBytes;
    public long CompletedTransferBytes
    {
        get => _completedTransferBytes;
        private set => SetProperty(ref _completedTransferBytes, Math.Max(0, value));
    }

    private bool _isRetryReady;
    private bool _isRetryStarting;

    public bool CanRetry =>
        (HasFailed || IsCancelled || RetryableSegmentCount > 0)
        && _isRetryReady
        && !_isRetryStarting;

    public bool CanRun => GetRunnableOutputPath() is not null || GetRunnableOutputDirectory() is not null;

    public CancellationToken CancellationToken => _cancellation.Token;

    private int _downloadAttempt;

    internal bool TryBeginRetry()
    {
        if (!CanRetry)
        {
            return false;
        }

        _isRetryStarting = true;
        OnPropertyChanged(nameof(CanRetry));
        return true;
    }

    internal void CancelRetryPreparation()
    {
        _isRetryStarting = false;
        OnPropertyChanged(nameof(CanRetry));
    }

    internal int BeginDownloadAttempt()
    {
        if (_cancellation.IsCancellationRequested)
        {
            _cancellation.Dispose();
            _cancellation = new CancellationTokenSource();
        }

        _isRetryReady = false;
        _isRetryStarting = false;
        _downloadStartedAt = DateTimeOffset.Now;
        _attemptTransferredBytes = 0;
        _remainingBytesEstimate = null;
        MetricsText = "";
        OnPropertyChanged(nameof(CanRetry));
        return ++_downloadAttempt;
    }

    internal bool IsCurrentDownloadAttempt(int attempt) => _downloadAttempt == attempt;

    internal void CompleteDownloadAttempt()
    {
        if (IsPaused)
        {
            Resume();
        }

        if (_downloadStartedAt is { } startedAt)
        {
            RefreshMetricsText(DateTimeOffset.Now - startedAt, isFinal: true);
        }

        _isRetryReady = true;
        OnPropertyChanged(nameof(CanRetry));
    }

    public static DownloadEntry Restore(DownloadHistoryItem history)
    {
        var wasInterrupted = history.Status is "Queued" or "Downloading" or "Checking PAR2" or "Extracting";
        var knownStatus = history.Status is "Queued"
            or "Downloading"
            or "Checking PAR2"
            or "Extracting"
            or "Completed"
            or "Completed with warnings"
            or "Failed"
            or "Cancelled";
        var status = wasInterrupted || !knownStatus ? "Failed" : history.Status;
        var failureDetails = wasInterrupted
            ? "The application closed before this download finished. Retry it to continue."
            : !knownStatus
                ? $"The saved status '{history.Status}' was not recognized. Retry this download to continue."
                : history.FailureDetails ?? "";
        var entry = new DownloadEntry(
            history.Name,
            history.SourcePath,
            history.TemporaryDirectory,
            history.Id,
            history.ResumeDirectory,
            history.SourceFingerprint)
        {
            Progress = double.IsFinite(history.Progress)
                ? Math.Clamp(history.Progress, 0, 100)
                : 0,
            ProgressText = history.ProgressText ?? "Restored from history",
            FailureDetails = failureDetails,
            WarningsText = history.WarningsText ?? "",
            OutputPaths = history.OutputPaths ?? [],
            ExtractedDirectories = history.ExtractedDirectories ?? [],
            RetryableSegmentCount = history.RetryableSegmentCount,
            MetricsText = history.MetricsText ?? "",
            CompletedDataBytes = history.CompletedDataBytes,
            CompletedElapsedSeconds = history.CompletedElapsedSeconds,
            CompletedTransferBytes = history.CompletedTransferBytes,
            ExtractionFailureDetails = history.ExtractionFailureDetails ?? ""
        };

        foreach (var logEntry in history.LogEntries ?? [])
        {
            entry.LogEntries.Add(logEntry);
        }

        if (wasInterrupted)
        {
            entry.AddLog("The application closed while this download was active; retry is available.");
        }

        entry.Status = status;
        if (entry.HasFailed || entry.IsCancelled || entry.RetryableSegmentCount > 0)
        {
            entry._isRetryReady = true;
            entry.OnPropertyChanged(nameof(CanRetry));
        }

        return entry;
    }

    public DownloadHistoryItem ToHistoryItem() => new(
        Name,
        SourcePath,
        TemporaryDirectory,
        Status,
        Progress,
        ProgressText,
        FailureDetails,
        WarningsText,
        OutputPaths.ToArray(),
        LogEntries.ToArray(),
        Id,
        ResumeDirectory,
        RetryableSegmentCount,
        MetricsText,
        SourceFingerprint,
        ExtractedDirectories.ToArray(),
        CompletedDataBytes,
        CompletedElapsedSeconds,
        CompletedTransferBytes,
        ExtractionFailureDetails);

    public void AddLog(string message)
    {
        var singleLineMessage = message.ReplaceLineEndings(" ").Trim();
        if (string.IsNullOrWhiteSpace(singleLineMessage))
        {
            return;
        }

        var logEntry = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}  {singleLineMessage}";
        if (logEntry.Length > MaximumLogEntryLength)
        {
            logEntry = string.Concat(logEntry.AsSpan(0, MaximumLogEntryLength - 3), "...");
        }

        LogEntries.Insert(0, logEntry);
        if (LogEntries.Count > MaximumLogEntries)
        {
            LogEntries.RemoveAt(LogEntries.Count - 1);
        }
    }

    public void SetFailureDetails(string details) => FailureDetails = details;

    internal void SetExtractionFailure(string? details) =>
        ExtractionFailureDetails = details?.Trim() ?? "";

    internal void RemoveExtractedDirectories(IEnumerable<string> directories)
    {
        var removedDirectories = directories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        ExtractedDirectories = ExtractedDirectories
            .Where(directory => !removedDirectories.Contains(directory))
            .ToArray();
    }

    internal void ClearResumeDirectoryIfRemoved(IEnumerable<string> directories)
    {
        if (ResumeDirectory is not null
            && directories.Contains(ResumeDirectory, StringComparer.OrdinalIgnoreCase))
        {
            ResumeDirectory = null;
            OnPropertyChanged(nameof(ResumeDirectory));
            OnPropertyChanged(nameof(CanRemoveRelatedFiles));
        }
    }

    public void ResetForRetry()
    {
        FailureDetails = "";
        WarningsText = "";
        SetExtractionFailure("");
        RetryableSegmentCount = 0;
        Progress = 0;
        ProgressText = "Retrying download";
        _downloadStartedAt = null;
        _attemptTransferredBytes = 0;
        _remainingBytesEstimate = null;
        MetricsText = "";
        Status = "Queued";
    }

    public string EnsureResumeDirectory(string downloadDirectory)
    {
        if (IsValidResumeDirectory(ResumeDirectory))
        {
            return ResumeDirectory!;
        }

        ResumeDirectory = Path.Combine(
            Path.GetFullPath(downloadDirectory),
            ".usenet-resume",
            Id.ToString("N"));
        OnPropertyChanged(nameof(ResumeDirectory));
        OnPropertyChanged(nameof(CanRemoveRelatedFiles));
        return ResumeDirectory;
    }

    public bool IsValidResumeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            return string.Equals(
                    Path.GetFileName(fullPath),
                    Id.ToString("N"),
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    Path.GetFileName(Path.GetDirectoryName(fullPath)),
                    ".usenet-resume",
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    internal void UpdateTransferMetrics(long transferredBytes, long? remainingBytesEstimate)
    {
        _attemptTransferredBytes = Math.Max(0, transferredBytes);
        _remainingBytesEstimate = remainingBytesEstimate is >= 0
            ? remainingBytesEstimate
            : null;

        if (_downloadStartedAt is { } startedAt)
        {
            RefreshMetricsText(DateTimeOffset.Now - startedAt, isFinal: false);
        }
    }

    internal void RecordCompletedMetrics(
        long completedDataBytes,
        long transferredBytes,
        double elapsedSeconds)
    {
        CompletedDataBytes = completedDataBytes;
        CompletedTransferBytes = CompletedTransferBytes > long.MaxValue - Math.Max(0, transferredBytes)
            ? long.MaxValue
            : CompletedTransferBytes + Math.Max(0, transferredBytes);
        if (double.IsFinite(elapsedSeconds) && elapsedSeconds > 0)
        {
            CompletedElapsedSeconds += elapsedSeconds;
        }
    }

    public bool Pause()
    {
        lock (_pauseLock)
        {
            if (Status != "Downloading" || _resumeSignal is not null)
            {
                return false;
            }

            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(DisplayStatus));
        if (_downloadStartedAt is { } startedAt)
        {
            RefreshMetricsText(DateTimeOffset.Now - startedAt, isFinal: false);
        }

        return true;
    }

    public bool Resume()
    {
        TaskCompletionSource? resumeSignal;
        lock (_pauseLock)
        {
            resumeSignal = _resumeSignal;
            if (resumeSignal is null)
            {
                return false;
            }

            _resumeSignal = null;
        }

        resumeSignal.TrySetResult();
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(DisplayStatus));
        if (_downloadStartedAt is { } startedAt)
        {
            RefreshMetricsText(DateTimeOffset.Now - startedAt, isFinal: false);
        }

        return true;
    }

    internal Task WaitWhilePausedAsync(CancellationToken cancellationToken)
    {
        Task? resumeTask;
        lock (_pauseLock)
        {
            resumeTask = _resumeSignal?.Task;
        }

        return resumeTask is null
            ? Task.CompletedTask
            : resumeTask.WaitAsync(cancellationToken);
    }

    private void RefreshMetricsText(TimeSpan elapsed, bool isFinal)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var elapsedText = FormatDuration(elapsed);
        var speed = elapsed.TotalSeconds <= 0
            ? 0
            : _attemptTransferredBytes / elapsed.TotalSeconds;
        var pausedPrefix = IsPaused ? "Paused | " : "";
        if (isFinal)
        {
            MetricsText = speed > 0
                ? $"{pausedPrefix}Average {FormatSpeed(speed)} | Elapsed {elapsedText}"
                : $"{pausedPrefix}Elapsed {elapsedText}";
            return;
        }

        if (speed <= 0)
        {
            MetricsText = $"{pausedPrefix}Elapsed {elapsedText} | Estimating speed";
            return;
        }

        var etaText = "";
        if (_remainingBytesEstimate is > 0)
        {
            var etaSeconds = Math.Min(
                TimeSpan.MaxValue.TotalSeconds,
                _remainingBytesEstimate.Value / speed);
            etaText = $" | ETA ~{FormatDuration(TimeSpan.FromSeconds(etaSeconds))}";
        }

        MetricsText = $"{pausedPrefix}{FormatSpeed(speed)} | Elapsed {elapsedText}{etaText}";
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        var value = Math.Max(0, bytesPerSecond);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value.ToString("0.0", CultureInfo.CurrentCulture)} {units[unitIndex]}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        var totalHours = (int)Math.Min(int.MaxValue, Math.Floor(duration.TotalHours));
        return totalHours > 0
            ? $"{totalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public string? GetRunnableOutputPath() =>
        OutputPaths.FirstOrDefault(path =>
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Path.GetExtension(path), ".par2", StringComparison.OrdinalIgnoreCase)
            && File.Exists(path));

    public string? GetRunnableOutputDirectory() =>
        ExtractedDirectories.FirstOrDefault(Directory.Exists);

    public void SetSourceFingerprint(string fingerprint) =>
        SourceFingerprint = NormalizeFingerprint(fingerprint);

    public void AddExtractedDirectory(string directory)
    {
        var fullPath = Path.GetFullPath(directory);
        if (!Directory.Exists(fullPath)
            || ExtractedDirectories.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        ExtractedDirectories = ExtractedDirectories.Append(fullPath).ToArray();
    }

    public void ReportUnavailableArticles(int count, string? details = null)
    {
        if (count <= 0)
        {
            return;
        }

        var summary = $"{count:N0} article(s) unavailable so far.";
        WarningsText = string.IsNullOrWhiteSpace(details)
            ? summary
            : $"{summary}{Environment.NewLine}{details}";
    }

    public void SetDownloadWarnings(string warnings)
    {
        if (!string.IsNullOrWhiteSpace(warnings))
        {
            WarningsText = warnings;
        }
    }

    public void AddWarning(string warning)
    {
        if (string.IsNullOrWhiteSpace(warning)
            || WarningsText.Contains(warning, StringComparison.Ordinal))
        {
            return;
        }

        WarningsText = string.IsNullOrWhiteSpace(WarningsText)
            ? warning
            : $"{WarningsText} {warning}";
    }

    public void Cancel()
    {
        if (!_cancellation.IsCancellationRequested)
        {
            _cancellation.Cancel();
        }
    }

    private static string NormalizeFingerprint(string? fingerprint) =>
        fingerprint is { Length: 64 } && fingerprint.All(Uri.IsHexDigit)
            ? fingerprint.ToUpperInvariant()
            : "";
}
