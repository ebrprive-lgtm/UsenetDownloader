using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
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
    private readonly GitHubReleaseService _releaseService = new();
    private DispatcherQueueTimer? _historySaveTimer;
    private bool _isRestoringDownloadHistory;
    private bool _downloadHistoryIsDirty;
    private bool _historySaveErrorReported;

    public ObservableCollection<DownloadEntry> Downloads { get; } = [];
    public bool HasDownloads => Downloads.Count > 0;
    public bool HasHistoryToClear => Downloads.Any(download => !download.IsActive);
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

        _isRestoringDownloadHistory = true;
        try
        {
            foreach (var item in history)
            {
                Downloads.Add(DownloadEntry.Restore(item));
            }
        }
        finally
        {
            _isRestoringDownloadHistory = false;
        }

        if (history.Any(item => item.Status is "Queued" or "Downloading" or "Checking PAR2"))
        {
            MarkDownloadHistoryDirty();
        }
    }

    private void OnDownloadsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasDownloads));
        OnPropertyChanged(nameof(HasHistoryToClear));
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
        if (e.PropertyName == nameof(SettingsViewModel.HasValidatedServer))
        {
            OnPropertyChanged(nameof(HasValidatedServer));
            OnPropertyChanged(nameof(IsEmptyQueueServerInvalid));
            OnPropertyChanged(nameof(EmptyQueueHeader));
            OnPropertyChanged(nameof(EmptyQueueInstructions));
            OnPropertyChanged(nameof(ShouldShowEmptyQueueSettingsButton));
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

    public void LogDownloadEvent(DownloadEntry entry, string message)
    {
        entry.AddLog(message);
        LogEvent($"{entry.Name}: {message}");
        MarkDownloadHistoryDirty();
    }

    public void ClearLog() => LogEntries.Clear();

    public string GetLogText() => string.Join(
        Environment.NewLine,
        LogEntries.Reverse());
}
