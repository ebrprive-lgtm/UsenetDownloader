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

    public ObservableCollection<DownloadEntry> Downloads { get; } = [];
    public bool HasDownloads => Downloads.Count > 0;

    public MainPageViewModel()
    {
        Downloads.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasDownloads));
    }

    private string _serverName = "";
    public string ServerName
    {
        get => _serverName;
        set => SetProperty(ref _serverName, value);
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
        set => SetProperty(ref _par2ExecutablePath, value);
    }

    private string _settingsStatus = "Enter your provider details, then test the connection.";
    public string SettingsStatus
    {
        get => _settingsStatus;
        set => SetProperty(ref _settingsStatus, value);
    }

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
            var (settings, password) = await _settingsStore.LoadAsync();
            ApplySettings(settings);
            Password = password;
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

    public void SetDownloadPath(string path) => DownloadPath = path;

    public void SetPar2ExecutablePath(string path) => Par2ExecutablePath = path;

    public void ReportStatus(string message) => SettingsStatus = message;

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

        if (!TryBuildSettings(out var settings, out var error))
        {
            SettingsStatus = error;
            return false;
        }

        try
        {
            Directory.CreateDirectory(settings.DownloadPath);
            await _settingsStore.SaveAsync(settings, Password);
            _downloadService.UpdateLimits(settings);

            var acceptedFiles = new List<NzbImportFile>();
            foreach (var file in files)
            {
                if (!string.Equals(Path.GetExtension(file.Path), ".nzb", StringComparison.OrdinalIgnoreCase))
                {
                    SettingsStatus = $"Skipped unsupported file: {file.DisplayName}";
                    continue;
                }

                acceptedFiles.Add(file);
            }

            if (acceptedFiles.Count == 0)
            {
                return false;
            }

            await _downloadRecoveryGate.WaitAsync();
            try
            {
                var queuedDownloads = new List<(
                    string Path,
                    string DisplayName,
                    string? TemporaryDirectory,
                    DownloadEntry Entry,
                    Progress<DownloadProgress> Progress)>();
                foreach (var file in acceptedFiles)
                {
                    var entry = new DownloadEntry(file.DisplayName);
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

            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or COMException)
        {
            SettingsStatus = $"Could not start the download: {exception.Message}";
            return false;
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
            await _settingsStore.SaveAsync(settings, Password);
            _downloadService.UpdateLimits(settings);
            SettingsStatus = "Settings saved.";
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
