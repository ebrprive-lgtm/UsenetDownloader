using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.ViewModels;

public partial class MainPageViewModel : ObservableObject
{
    private const int MaximumLogEntries = 500;
    private static readonly Version CurrentVersion = GetAppVersionNumber();
    private readonly NzbDownloadService _downloadService = new();
    private readonly GitHubReleaseService _releaseService = new();

    public ObservableCollection<DownloadEntry> Downloads { get; } = [];
    public bool HasDownloads => Downloads.Count > 0;
    public ObservableCollection<string> LogEntries { get; } = [];
    public bool HasLogEntries => LogEntries.Count > 0;
    public string AppVersion { get; } = $"v{CurrentVersion}";
    public SettingsViewModel Settings { get; }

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

    private Uri? _updateUri;
    public Uri? UpdateUri
    {
        get => _updateUri;
        private set => SetProperty(ref _updateUri, value);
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

    public string EmptyQueueInstructions
    {
        get
        {
            var instructions = new List<string>();
            if (string.IsNullOrWhiteSpace(Settings.Form.ServerName))
            {
                instructions.Add("Configure a Usenet server in Settings before adding NZB files.");
            }

            if (!Par2RecoveryService.IsExecutableAvailable(Settings.Form.Par2ExecutablePath))
            {
                instructions.Add("PAR2 repair is unavailable until you configure par2.exe; NZB downloads can still be added.");
            }

            return instructions.Count == 0
                ? "Drop NZB files here, or choose Add NZB to browse."
                : string.Join(" ", instructions);
        }
    }

    public MainPageViewModel()
    {
        Settings = new SettingsViewModel(
            settings => _downloadService.UpdateLimits(settings),
            LogEvent);
        Settings.Form.PropertyChanged += OnSettingsFormPropertyChanged;
        Downloads.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasDownloads));
        LogEntries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasLogEntries));
    }

    public Task LoadAsync() => Settings.LoadAsync();

    private void OnSettingsFormPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsForm.ServerName)
            or nameof(SettingsForm.Par2ExecutablePath))
        {
            OnPropertyChanged(nameof(MissingSettingsMessage));
            OnPropertyChanged(nameof(HasMissingSettings));
            OnPropertyChanged(nameof(EmptyQueueInstructions));
        }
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

    public void ClearLog() => LogEntries.Clear();

    public string GetLogText() => string.Join(
        Environment.NewLine,
        LogEntries.Reverse());
}
