using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text.Json;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.ViewModels;

public partial class MainPageViewModel : ObservableObject
{
    private static readonly TimeSpan ConnectionTestTimeout = TimeSpan.FromSeconds(15);
    private readonly SettingsStore _settingsStore = new();
    private readonly NzbDownloadService _downloadService = new();
    private readonly Par2RecoveryService _par2RecoveryService = new();
    private readonly SemaphoreSlim _downloadRecoveryGate = new(1, 1);
    private readonly HashSet<string> _pendingNzbPaths = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<DownloadEntry> Downloads { get; } = [];
    public bool HasDownloads => Downloads.Count > 0;
    public string AppVersion { get; } = GetAppVersion();

    private static string GetAppVersion()
    {
        var version = typeof(MainPageViewModel).Assembly.GetName().Version
            ?? throw new InvalidOperationException("The application assembly version is not defined.");
        return $"v{version.Major}.{version.Minor}.{version.Build}";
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
            if (string.IsNullOrWhiteSpace(ServerName))
            {
                instructions.Add("Configure a Usenet server in Settings before adding NZB files.");
            }

            if (!Par2RecoveryService.IsExecutableAvailable(Par2ExecutablePath))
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
        Downloads.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasDownloads));
    }

    private string _serverName = "";
    public string ServerName
    {
        get => _serverName;
        set
        {
            if (SetProperty(ref _serverName, value))
            {
                OnPropertyChanged(nameof(MissingSettingsMessage));
                OnPropertyChanged(nameof(HasMissingSettings));
                OnPropertyChanged(nameof(EmptyQueueInstructions));
            }
        }
    }

    private string _port = "563";
    public string Port
    {
        get => _port;
        set => SetProperty(ref _port, value);
    }

    private string _username = "";
    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    private string _password = "";
    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    private string _archivePasswords = "";
    public string ArchivePasswords
    {
        get => _archivePasswords;
        set => SetProperty(ref _archivePasswords, value);
    }

    private bool _useTls = true;
    public bool UseTls
    {
        get => _useTls;
        set => SetProperty(ref _useTls, value);
    }

    private string _downloadPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "UsenetDownloads");
    public string DownloadPath
    {
        get => _downloadPath;
        set => SetProperty(ref _downloadPath, value);
    }

    private string _connectionsPerDownload = "4";
    public string ConnectionsPerDownload
    {
        get => _connectionsPerDownload;
        set => SetProperty(ref _connectionsPerDownload, value);
    }

    private string _maxServerConnections = "8";
    public string MaxServerConnections
    {
        get => _maxServerConnections;
        set => SetProperty(ref _maxServerConnections, value);
    }

    private string _simultaneousDownloads = "2";
    public string SimultaneousDownloads
    {
        get => _simultaneousDownloads;
        set => SetProperty(ref _simultaneousDownloads, value);
    }

    private string _par2ExecutablePath = "par2.exe";
    public string Par2ExecutablePath
    {
        get => _par2ExecutablePath;
        set
        {
            if (SetProperty(ref _par2ExecutablePath, value))
            {
                OnPropertyChanged(nameof(MissingSettingsMessage));
                OnPropertyChanged(nameof(HasMissingSettings));
                OnPropertyChanged(nameof(EmptyQueueInstructions));
            }
        }
    }

    private string _settingsStatus = "Enter your provider details, then test the connection.";
    public string SettingsStatus
    {
        get => _settingsStatus;
        set => SetProperty(ref _settingsStatus, value);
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

    private string _connectionTestMessage = "";
    public string ConnectionTestMessage
    {
        get => _connectionTestMessage;
        set => SetProperty(ref _connectionTestMessage, value);
    }

    private string _connectionTestDetails = "";
    public string ConnectionTestDetails
    {
        get => _connectionTestDetails;
        set => SetProperty(ref _connectionTestDetails, value);
    }

    private bool? _connectionTestSucceeded;
    public bool? ConnectionTestSucceeded
    {
        get => _connectionTestSucceeded;
        set => SetProperty(ref _connectionTestSucceeded, value);
    }

    public async Task LoadAsync()
    {
        try
        {
            var (settings, password, archivePasswords) = await _settingsStore.LoadAsync();
            ApplySettings(settings);
            Password = password;
            ArchivePasswords = archivePasswords;
            _downloadService.UpdateLimits(settings);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or COMException)
        {
            SettingsStatus = $"Could not load saved settings: {exception.Message}";
        }
    }

    public void SetPassword(string password) => Password = password;

    public IReadOnlyList<string> GetArchivePasswords() =>
        ArchivePasswords.Split(
            new[] { "\r\n", "\r", "\n" },
            StringSplitOptions.RemoveEmptyEntries);

    public void SetDownloadPath(string path) => DownloadPath = path;

    public void SetPar2ExecutablePath(string path) => Par2ExecutablePath = path;

    public void ReportStatus(string message) => SettingsStatus = message;

    public void ReportMainStatus(string message) => MainStatus = message;

    public void NotifyAddNzbAttempt() => MainStatus = GetAddNzbNotice();

    public bool IsNzbAlreadyQueued(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return _pendingNzbPaths.Contains(fullPath)
            || Downloads.Any(download =>
                string.Equals(download.SourcePath, fullPath, StringComparison.OrdinalIgnoreCase));
    }

    public void RemoveDownload(DownloadEntry entry) => Downloads.Remove(entry);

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

        if (!TryBuildSettings(out var settings, out var error))
        {
            SettingsStatus = error;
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
            await _settingsStore.SaveAsync(settings, Password, ArchivePasswords);
            _downloadService.UpdateLimits(settings);

            await _downloadRecoveryGate.WaitAsync();
            try
            {
                var queuedDownloads = new List<(
                    string Path,
                    string DisplayName,
                    string? TemporaryDirectory,
                    DownloadEntry Entry,
                    Progress<DownloadProgress> Progress)>();
                foreach (var (file, sourcePath) in acceptedFiles)
                {
                    var entry = new DownloadEntry(file.DisplayName, sourcePath);
                    var progress = new Progress<DownloadProgress>(update =>
                    {
                        entry.Progress = update.Percentage;
                        entry.ProgressText = update.Status;
                        if (update.UnavailableArticleCount is int unavailableArticleCount)
                        {
                            entry.ReportUnavailableArticles(unavailableArticleCount);
                        }
                    });
                    queuedDownloads.Add((
                        file.Path,
                        file.DisplayName,
                        file.TemporaryDirectory,
                        entry,
                        progress));
                }

                for (var index = queuedDownloads.Count - 1; index >= 0; index--)
                {
                    Downloads.Insert(0, queuedDownloads[index].Entry);
                }

                foreach (var download in queuedDownloads)
                {
                    download.Entry.Status = "Downloading";
                    _ = RunDownloadAsync(
                        download.Path,
                        settings,
                        Password,
                        download.Entry,
                        download.Progress,
                        download.TemporaryDirectory);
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
            SettingsStatus = $"Could not start the download: {exception.Message}";
            MainStatus = SettingsStatus;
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

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (!TryBuildSettings(out var settings, out var error))
        {
            SettingsStatus = error;
            return;
        }

        try
        {
            await _settingsStore.SaveAsync(settings, Password, ArchivePasswords);
            _downloadService.UpdateLimits(settings);
            SettingsStatus = "Settings saved.";
            MainStatus = "";
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or COMException)
        {
            SettingsStatus = $"Could not save settings: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (!TryBuildSettings(out var settings, out var error))
        {
            SetConnectionTestResult("Connection test failed.", error, false);
            return;
        }

        SetConnectionTestResult("Testing connection...", "Testing connection...", null);
        using var timeout = new CancellationTokenSource(ConnectionTestTimeout);
        try
        {
            await NntpConnection.TestAsync(settings, Password, timeout.Token);
            SetConnectionTestResult("Connection successful.", "Connection successful.", true);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            SetConnectionTestResult(
                "Connection test timed out.",
                $"No response was received within {ConnectionTestTimeout.TotalSeconds:N0} seconds. Check the server name, port, TLS setting, and network.",
                false);
        }
        catch (Exception exception) when (exception is IOException
            or SocketException
            or AuthenticationException
            or ArgumentException
            or UnauthorizedAccessException)
        {
            SetConnectionTestResult("Connection failed.", exception.ToString(), false);
        }
    }

    private void SetConnectionTestResult(string message, string details, bool? succeeded)
    {
        ConnectionTestMessage = message;
        ConnectionTestDetails = details;
        ConnectionTestSucceeded = succeeded;
    }

    private List<string> GetMissingSettings()
    {
        var missingSettings = new List<string>();
        if (string.IsNullOrWhiteSpace(ServerName))
        {
            missingSettings.Add("Usenet server");
        }

        if (!Par2RecoveryService.IsExecutableAvailable(Par2ExecutablePath))
        {
            missingSettings.Add("PAR2 executable");
        }

        return missingSettings;
    }

    private string GetAddNzbNotice()
    {
        var missingSettings = GetMissingSettings();
        if (missingSettings.Count == 0)
        {
            return "";
        }

        if (string.IsNullOrWhiteSpace(ServerName))
        {
            var message = $"{MissingSettingsMessage} A Usenet server is required before downloads can be queued. Open Settings to configure it.";
            if (!Par2RecoveryService.IsExecutableAvailable(Par2ExecutablePath))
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
        string? temporaryDirectory)
    {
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
                entry.ProgressText = exception.Message;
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
            CleanupStagingDirectory(temporaryDirectory, entry);
        }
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

            var recoveryProgress = new Progress<DownloadProgress>(update =>
            {
                entry.Progress = Math.Max(entry.Progress, update.Percentage);
                entry.ProgressText = update.Status;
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

    private bool TryBuildSettings(out ServerSettings settings, out string error)
    {
        settings = new ServerSettings();
        error = "";

        if (string.IsNullOrWhiteSpace(ServerName) || ServerName.Contains('\r') || ServerName.Contains('\n'))
        {
            error = "Enter a valid Usenet server name.";
            return false;
        }

        if (!int.TryParse(Port, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            error = "Port must be between 1 and 65535.";
            return false;
        }

        if (!int.TryParse(ConnectionsPerDownload, NumberStyles.None, CultureInfo.InvariantCulture, out var perDownload)
            || perDownload is < 1 or > 32)
        {
            error = "Connections per download must be between 1 and 32.";
            return false;
        }

        if (!int.TryParse(MaxServerConnections, NumberStyles.None, CultureInfo.InvariantCulture, out var serverLimit)
            || serverLimit is < 1 or > 64)
        {
            error = "Maximum server connections must be between 1 and 64.";
            return false;
        }

        if (!int.TryParse(SimultaneousDownloads, NumberStyles.None, CultureInfo.InvariantCulture, out var downloadLimit)
            || downloadLimit is < 1 or > 16)
        {
            error = "Simultaneous downloads must be between 1 and 16.";
            return false;
        }

        if (Username.Contains('\r') || Username.Contains('\n') || Password.Contains('\r') || Password.Contains('\n'))
        {
            error = "Username and password cannot contain line breaks.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(DownloadPath))
        {
            error = "Choose a download folder.";
            return false;
        }

        try
        {
            settings = new ServerSettings
            {
                Host = ServerName.Trim(),
                Port = port,
                Username = Username,
                UseTls = UseTls,
                DownloadPath = Path.GetFullPath(DownloadPath.Trim()),
                ConnectionsPerDownload = perDownload,
                MaxServerConnections = serverLimit,
                MaxSimultaneousDownloads = downloadLimit,
                Par2ExecutablePath = string.IsNullOrWhiteSpace(Par2ExecutablePath)
                    ? "par2.exe"
                    : Par2ExecutablePath.Trim()
            };
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"The download folder path is invalid: {exception.Message}";
            return false;
        }

        if (string.IsNullOrEmpty(settings.Username) != string.IsNullOrEmpty(Password))
        {
            error = "Enter both the username and password, or leave both blank.";
            return false;
        }

        return true;
    }

    private void ApplySettings(ServerSettings settings)
    {
        ServerName = settings.Host;
        Port = settings.Port.ToString(CultureInfo.InvariantCulture);
        Username = settings.Username;
        UseTls = settings.UseTls;
        DownloadPath = settings.DownloadPath;
        ConnectionsPerDownload = settings.ConnectionsPerDownload.ToString(CultureInfo.InvariantCulture);
        MaxServerConnections = settings.MaxServerConnections.ToString(CultureInfo.InvariantCulture);
        SimultaneousDownloads = settings.MaxSimultaneousDownloads.ToString(CultureInfo.InvariantCulture);
        Par2ExecutablePath = string.IsNullOrWhiteSpace(settings.Par2ExecutablePath)
            ? "par2.exe"
            : settings.Par2ExecutablePath;
    }
}
