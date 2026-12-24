using CommunityToolkit.Mvvm.ComponentModel;

namespace UsenetDownloader.Models;

public partial class DownloadEntry : ObservableObject
{
    private readonly CancellationTokenSource _cancellation = new();

    public DownloadEntry(string name, string sourcePath)
    {
        Name = name;
        SourcePath = sourcePath;
    }

    public string Name { get; }

    public string SourcePath { get; }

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
            }
        }
    }

    private string _progressText = "Waiting";
    public string ProgressText
    {
        get => _progressText;
        set => SetProperty(ref _progressText, value);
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

    public bool CanRun => GetRunnableOutputPath() is not null;

    public CancellationToken CancellationToken => _cancellation.Token;

    public string? GetRunnableOutputPath() =>
        OutputPaths.FirstOrDefault(path =>
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Path.GetExtension(path), ".par2", StringComparison.OrdinalIgnoreCase)
            && File.Exists(path));

    public void ReportUnavailableArticles(int count)
    {
        if (count <= 0 || !string.IsNullOrWhiteSpace(WarningsText))
        {
            return;
        }

        WarningsText = $"{count:N0} article(s) unavailable so far.";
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
