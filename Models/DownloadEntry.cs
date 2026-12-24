using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UsenetDownloader.Models;

public partial class DownloadEntry : ObservableObject
{
    private const int MaximumLogEntries = 200;
    private const int MaximumLogEntryLength = 500;
    private readonly CancellationTokenSource _cancellation = new();

    public DownloadEntry(string name, string sourcePath, string? temporaryDirectory = null)
    {
        Name = name;
        SourcePath = sourcePath;
        TemporaryDirectory = temporaryDirectory;
    }

    public string Name { get; }

    public string SourcePath { get; }

    public string? TemporaryDirectory { get; }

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
            }
        }
    }

    public bool IsActive => Status is "Queued" or "Downloading" or "Checking PAR2";

    public bool IsSuccessful => Status is "Completed" or "Completed with warnings";

    public bool HasFailed => Status == "Failed";

    public bool IsCancelled => Status == "Cancelled";

    public bool HasWarnings => !string.IsNullOrWhiteSpace(WarningsText);

    private bool _isRetryReady;
    private bool _isRetryStarting;

    public bool CanRetry =>
        HasFailed && _isRetryReady && !_isRetryStarting && !_cancellation.IsCancellationRequested;

    public bool CanRun => GetRunnableOutputPath() is not null;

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
        _isRetryReady = false;
        _isRetryStarting = false;
        OnPropertyChanged(nameof(CanRetry));
        return ++_downloadAttempt;
    }

    internal bool IsCurrentDownloadAttempt(int attempt) => _downloadAttempt == attempt;

    internal void CompleteDownloadAttempt()
    {
        _isRetryReady = true;
        OnPropertyChanged(nameof(CanRetry));
    }

    public static DownloadEntry Restore(DownloadHistoryItem history)
    {
        var wasInterrupted = history.Status is "Queued" or "Downloading" or "Checking PAR2";
        var knownStatus = history.Status is "Queued"
            or "Downloading"
            or "Checking PAR2"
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
        var entry = new DownloadEntry(history.Name, history.SourcePath, history.TemporaryDirectory)
        {
            Progress = double.IsFinite(history.Progress)
                ? Math.Clamp(history.Progress, 0, 100)
                : 0,
            ProgressText = history.ProgressText ?? "Restored from history",
            FailureDetails = failureDetails,
            WarningsText = history.WarningsText ?? "",
            OutputPaths = history.OutputPaths ?? []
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
        if (entry.HasFailed)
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
        LogEntries.ToArray());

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

    public void ResetForRetry()
    {
        FailureDetails = "";
        WarningsText = "";
        OutputPaths = Array.Empty<string>();
        Progress = 0;
        ProgressText = "Retrying download";
        Status = "Queued";
    }

    public string? GetRunnableOutputPath() =>
        OutputPaths.FirstOrDefault(path =>
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Path.GetExtension(path), ".par2", StringComparison.OrdinalIgnoreCase)
            && File.Exists(path));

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
}
