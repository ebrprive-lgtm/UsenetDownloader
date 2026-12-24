using System.ComponentModel;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private static readonly TimeSpan ConnectionTestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SettingsSaveDebounce = TimeSpan.FromMilliseconds(400);
    private readonly SettingsStore _settingsStore = new();
    private readonly Action<ServerSettings> _settingsApplied;
    private readonly Action<string> _logEvent;
    private CancellationTokenSource? _pendingSaveCancellation;
    private Task? _pendingSaveTask;
    private bool _isApplyingSettings;

    public SettingsForm Form { get; } = new();

    private string _settingsStatus = "";
    public string SettingsStatus
    {
        get => _settingsStatus;
        private set
        {
            if (SetProperty(ref _settingsStatus, value))
            {
                OnPropertyChanged(nameof(HasSettingsStatus));
            }
        }
    }

    public bool HasSettingsStatus => !string.IsNullOrWhiteSpace(SettingsStatus);

    private string _connectionTestMessage = "";
    public string ConnectionTestMessage
    {
        get => _connectionTestMessage;
        private set => SetProperty(ref _connectionTestMessage, value);
    }

    private string _connectionTestDetails = "";
    public string ConnectionTestDetails
    {
        get => _connectionTestDetails;
        private set => SetProperty(ref _connectionTestDetails, value);
    }

    private bool? _connectionTestSucceeded;
    public bool? ConnectionTestSucceeded
    {
        get => _connectionTestSucceeded;
        private set => SetProperty(ref _connectionTestSucceeded, value);
    }

    public SettingsViewModel(Action<ServerSettings> settingsApplied, Action<string> logEvent)
    {
        _settingsApplied = settingsApplied;
        _logEvent = logEvent;
        Form.PropertyChanged += OnFormPropertyChanged;
    }

    public async Task LoadAsync()
    {
        try
        {
            var (settings, password, archivePasswords) = await _settingsStore.LoadAsync();
            _isApplyingSettings = true;
            ApplySettings(settings);
            Form.Password = password;
            Form.ArchivePasswords = archivePasswords;
            _settingsApplied(settings);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or COMException)
        {
            SettingsStatus = $"Could not load saved settings: {exception.Message}";
        }
        finally
        {
            _isApplyingSettings = false;
        }
    }

    public async Task<bool> SaveSettingsAsync()
    {
        if (!TryBuildSettings(out var settings, out var error))
        {
            SettingsStatus = error;
            return false;
        }

        return await SaveSettingsAsync(settings);
    }

    internal async Task<bool> SaveSettingsAsync(ServerSettings settings)
    {
        try
        {
            await _settingsStore.SaveAsync(settings, Form.Password, Form.ArchivePasswords);
            _settingsApplied(settings);
            SettingsStatus = "";
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or COMException)
        {
            SettingsStatus = $"Could not save settings: {exception.Message}";
            return false;
        }
    }

    public async Task FlushPendingSaveAsync()
    {
        var pendingSaveTask = _pendingSaveTask;
        if (pendingSaveTask is null)
        {
            return;
        }

        _pendingSaveCancellation?.Cancel();
        await pendingSaveTask;
        await SaveSettingsAsync();
    }

    public IReadOnlyList<string> GetArchivePasswords() =>
        Form.ArchivePasswords.Split(
            new[] { "\r\n", "\r", "\n" },
            StringSplitOptions.RemoveEmptyEntries);

    public void ReportStatus(string message) => SettingsStatus = message;

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (!TryBuildSettings(out var settings, out var error))
        {
            _logEvent($"Connection test could not start: {error}");
            SetConnectionTestResult($"Connection test failed: {error}", error, false);
            return;
        }

        _logEvent(
            $"Connection test started (TLS {(settings.UseTls ? "enabled" : "disabled")}; "
            + $"authentication {(string.IsNullOrEmpty(settings.Username) ? "not configured" : "configured")}).");
        var testPassword = Form.Password;
        SetConnectionTestResult("Testing connection...", "Testing connection...", null);
        using var timeout = new CancellationTokenSource(ConnectionTestTimeout);
        try
        {
            var progress = new Progress<string>(message => _logEvent($"Connection test: {message}"));
            await NntpConnection.TestAsync(settings, testPassword, timeout.Token, progress);
            _logEvent("Connection test succeeded.");
            SetConnectionTestResult("Connection successful.", "Connection successful.", true);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            _logEvent($"Connection test timed out after {ConnectionTestTimeout.TotalSeconds:N0} seconds.");
            SetConnectionTestResult(
                $"Connection test timed out: no response after {ConnectionTestTimeout.TotalSeconds:N0} seconds.",
                $"No response was received within {ConnectionTestTimeout.TotalSeconds:N0} seconds. Check the server name, port, TLS setting, and network.",
                false);
        }
        catch (Exception exception) when (exception is IOException
            or SocketException
            or AuthenticationException
            or ArgumentException
            or UnauthorizedAccessException)
        {
            var safeMessage = exception.Message;
            if (!string.IsNullOrEmpty(settings.Host))
            {
                safeMessage = safeMessage.Replace(settings.Host, "[server]", StringComparison.OrdinalIgnoreCase);
            }

            if (!string.IsNullOrEmpty(settings.Username))
            {
                safeMessage = safeMessage.Replace(settings.Username, "[username]", StringComparison.Ordinal);
            }

            if (!string.IsNullOrEmpty(testPassword))
            {
                safeMessage = safeMessage.Replace(testPassword, "[password]", StringComparison.Ordinal);
            }

            safeMessage = safeMessage.ReplaceLineEndings(" ").Trim();
            _logEvent($"Connection test failed ({exception.GetType().Name}): {safeMessage}");
            var visibleError = safeMessage.Length > 160
                ? string.Concat(safeMessage.AsSpan(0, 157), "...")
                : safeMessage;
            SetConnectionTestResult($"Connection failed: {visibleError}", safeMessage, false);
        }
    }

    internal bool TryBuildSettings(out ServerSettings settings, out string error)
    {
        settings = new ServerSettings();
        error = "";

        if (string.IsNullOrWhiteSpace(Form.ServerName)
            || Form.ServerName.Contains('\r')
            || Form.ServerName.Contains('\n'))
        {
            error = "Enter a valid Usenet server name.";
            return false;
        }

        if (!int.TryParse(Form.Port, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            error = "Port must be between 1 and 65535.";
            return false;
        }

        if (!int.TryParse(Form.ConnectionsPerDownload, NumberStyles.None, CultureInfo.InvariantCulture, out var perDownload)
            || perDownload is < 1 or > 32)
        {
            error = "Connections per download must be between 1 and 32.";
            return false;
        }

        if (!int.TryParse(Form.MaxServerConnections, NumberStyles.None, CultureInfo.InvariantCulture, out var serverLimit)
            || serverLimit is < 1 or > 64)
        {
            error = "Maximum server connections must be between 1 and 64.";
            return false;
        }

        if (!int.TryParse(Form.SimultaneousDownloads, NumberStyles.None, CultureInfo.InvariantCulture, out var downloadLimit)
            || downloadLimit is < 1 or > 16)
        {
            error = "Simultaneous downloads must be between 1 and 16.";
            return false;
        }

        if (Form.Username.Contains('\r')
            || Form.Username.Contains('\n')
            || Form.Password.Contains('\r')
            || Form.Password.Contains('\n'))
        {
            error = "Username and password cannot contain line breaks.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Form.DownloadPath))
        {
            error = "Choose a download folder.";
            return false;
        }

        try
        {
            settings = new ServerSettings
            {
                Host = Form.ServerName.Trim(),
                Port = port,
                Username = Form.Username,
                UseTls = Form.UseTls,
                DownloadPath = Path.GetFullPath(Form.DownloadPath.Trim()),
                ConnectionsPerDownload = perDownload,
                MaxServerConnections = serverLimit,
                MaxSimultaneousDownloads = downloadLimit,
                Par2ExecutablePath = string.IsNullOrWhiteSpace(Form.Par2ExecutablePath)
                    ? "par2.exe"
                    : Form.Par2ExecutablePath.Trim()
            };
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            error = $"The download folder path is invalid: {exception.Message}";
            return false;
        }

        if (string.IsNullOrEmpty(settings.Username) != string.IsNullOrEmpty(Form.Password))
        {
            error = "Enter both the username and password, or leave both blank.";
            return false;
        }

        return true;
    }

    private void OnFormPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_isApplyingSettings)
        {
            ScheduleSettingsSave();
        }
    }

    private void ScheduleSettingsSave()
    {
        _pendingSaveCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _pendingSaveCancellation = cancellation;
        _pendingSaveTask = SaveSettingsAfterDelayAsync(cancellation);
    }

    private async Task SaveSettingsAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(SettingsSaveDebounce, cancellation.Token);
            if (ReferenceEquals(_pendingSaveCancellation, cancellation))
            {
                await SaveSettingsAsync();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_pendingSaveCancellation, cancellation))
            {
                _pendingSaveCancellation = null;
                _pendingSaveTask = null;
            }

            cancellation.Dispose();
        }
    }

    private void SetConnectionTestResult(string message, string details, bool? succeeded)
    {
        ConnectionTestMessage = message;
        ConnectionTestDetails = details;
        ConnectionTestSucceeded = succeeded;
    }

    private void ApplySettings(ServerSettings settings)
    {
        Form.ServerName = settings.Host;
        Form.Port = settings.Port.ToString(CultureInfo.InvariantCulture);
        Form.Username = settings.Username;
        Form.UseTls = settings.UseTls;
        Form.DownloadPath = settings.DownloadPath;
        Form.ConnectionsPerDownload = settings.ConnectionsPerDownload.ToString(CultureInfo.InvariantCulture);
        Form.MaxServerConnections = settings.MaxServerConnections.ToString(CultureInfo.InvariantCulture);
        Form.SimultaneousDownloads = settings.MaxSimultaneousDownloads.ToString(CultureInfo.InvariantCulture);
        Form.Par2ExecutablePath = string.IsNullOrWhiteSpace(settings.Par2ExecutablePath)
            ? "par2.exe"
            : settings.Par2ExecutablePath;
    }
}
