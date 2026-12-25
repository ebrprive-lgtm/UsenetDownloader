using UsenetDownloader.Models;
using UsenetDownloader.Services;
using UsenetDownloader.ViewModels;

namespace UsenetDownloader.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task LoadAsync_AppliesSavedSettingsAndPersistsStartupConnectionTest()
    {
        using var directory = new TemporaryDirectory();
        await using var server = new LocalNntpServer(async (testServer, stream, _, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            Assert.Equal(
                "AUTHINFO USER account",
                await testServer.ReadCommandAsync(reader, cancellationToken));
            await LocalNntpServer.WriteLineAsync(stream, "381 password required", cancellationToken);
            Assert.Equal(
                "AUTHINFO PASS secret",
                await testServer.ReadCommandAsync(reader, cancellationToken));
            await LocalNntpServer.WriteLineAsync(stream, "281 authentication accepted", cancellationToken);
            while (await testServer.ReadCommandAsync(reader, cancellationToken) is not null)
            {
            }
        });
        var store = new FakeSettingsStore
        {
            Settings = new ServerSettings
            {
                Host = "127.0.0.1",
                Port = server.Port,
                Username = "account",
                UseTls = false,
                DownloadPath = Path.Combine(directory.Path, "downloads"),
                ConnectionsPerDownload = 5,
                MaxServerConnections = 10,
                MaxSimultaneousDownloads = 3,
                MaxTransientArticleRetries = 4,
                RetryBackoffBaseSeconds = 5,
                AutoCleanupAbandonedData = true,
                AbandonedDataRetentionDays = 45,
                MaxDownloadSpeedKilobytesPerSecond = 512,
                UseDownloadSchedule = true,
                DownloadScheduleStart = "20:30",
                DownloadScheduleEnd = "06:45",
                ShowCompletionNotifications = false,
                AutoResumeInterruptedDownloads = false,
                AutoExtractRar = true,
                VerifiedFileRetentionDays = 7,
                ConnectionTestCount = 4,
                SuccessfulConnectionTestCount = 3,
                Par2ExecutablePath = "par2-custom.exe"
            },
            Password = "secret",
            ArchivePasswords = "first\r\nsecond"
        };
        ServerSettings? applied = null;
        var viewModel = new SettingsViewModel(settings => applied = settings, _ => { }, store);

        await viewModel.LoadAsync();

        Assert.Equal("127.0.0.1", viewModel.Form.ServerName);
        Assert.Equal(server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), viewModel.Form.Port);
        Assert.Equal("account", viewModel.Form.Username);
        Assert.Equal("secret", viewModel.Form.Password);
        Assert.Equal("first\r\nsecond", viewModel.Form.ArchivePasswords);
        Assert.Equal("5", viewModel.Form.ConnectionsPerDownload);
        Assert.Equal("10", viewModel.Form.MaxServerConnections);
        Assert.Equal("3", viewModel.Form.SimultaneousDownloads);
        Assert.Equal("4", viewModel.Form.MaxTransientArticleRetries);
        Assert.Equal("5", viewModel.Form.RetryBackoffBaseSeconds);
        Assert.True(viewModel.Form.AutoCleanupAbandonedData);
        Assert.Equal("45", viewModel.Form.AbandonedDataRetentionDays);
        Assert.Equal("512", viewModel.Form.MaxDownloadSpeedKilobytesPerSecond);
        Assert.True(viewModel.Form.UseDownloadSchedule);
        Assert.Equal("20:30", viewModel.Form.DownloadScheduleStart);
        Assert.Equal("06:45", viewModel.Form.DownloadScheduleEnd);
        Assert.False(viewModel.Form.ShowCompletionNotifications);
        Assert.False(viewModel.Form.AutoResumeInterruptedDownloads);
        Assert.True(viewModel.Form.AutoExtractRar);
        Assert.Equal("7", viewModel.Form.VerifiedFileRetentionDays);
        Assert.Equal("par2-custom.exe", viewModel.Form.Par2ExecutablePath);
        Assert.Equal(5, viewModel.ConnectionTestCount);
        Assert.Equal(4, viewModel.SuccessfulConnectionTestCount);
        Assert.Same(store.Settings, applied);
        Assert.True(viewModel.HasValidatedServer, viewModel.ConnectionTestDetails);
        Assert.Equal("Connection successful.", viewModel.ConnectionTestMessage);
        Assert.Equal(new[] { "AUTHINFO USER account", "AUTHINFO PASS secret" }, server.Commands.ToArray());
        await viewModel.FlushPendingSaveAsync();
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public async Task LoadAsync_LeavesSavedServerUnvalidatedWhenStartupTestFails()
    {
        using var directory = new TemporaryDirectory();
        await using var server = new LocalNntpServer(
            async (testServer, stream, _, cancellationToken) =>
            {
                using var reader = LocalNntpServer.CreateReader(stream);
                while (await testServer.ReadCommandAsync(reader, cancellationToken) is not null)
                {
                }
            },
            greeting: "502 access denied");
        var store = new FakeSettingsStore
        {
            Settings = new ServerSettings
            {
                Host = "127.0.0.1",
                Port = server.Port,
                UseTls = false,
                DownloadPath = Path.Combine(directory.Path, "downloads")
            }
        };
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);

        await viewModel.LoadAsync();

        Assert.False(viewModel.HasValidatedServer);
        Assert.False(viewModel.ConnectionTestSucceeded);
        Assert.Contains("Connection failed", viewModel.ConnectionTestMessage);
        Assert.Equal(1, viewModel.ConnectionTestCount);
        Assert.Equal(0, viewModel.SuccessfulConnectionTestCount);
        await viewModel.FlushPendingSaveAsync();
        Assert.Equal(1, store.Settings.ConnectionTestCount);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(4000, 3650)]
    public async Task LoadAsync_ClampsSavedVerifiedFileRetentionDays(int savedDays, int expectedDays)
    {
        var store = new FakeSettingsStore
        {
            Settings = new ServerSettings { VerifiedFileRetentionDays = savedDays }
        };
        ServerSettings? appliedSettings = null;
        var viewModel = new SettingsViewModel(settings => appliedSettings = settings, _ => { }, store);

        await viewModel.LoadAsync();

        Assert.Equal(expectedDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            viewModel.Form.VerifiedFileRetentionDays);
        Assert.Equal(expectedDays, appliedSettings?.VerifiedFileRetentionDays);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public async Task LoadAsync_ClampsSavedRetryAndAbandonedDataSettings()
    {
        var store = new FakeSettingsStore
        {
            Settings = new ServerSettings
            {
                MaxTransientArticleRetries = 99,
                RetryBackoffBaseSeconds = -1,
                AbandonedDataRetentionDays = 0
            }
        };
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);

        await viewModel.LoadAsync();

        Assert.Equal("10", viewModel.Form.MaxTransientArticleRetries);
        Assert.Equal("0", viewModel.Form.RetryBackoffBaseSeconds);
        Assert.Equal("1", viewModel.Form.AbandonedDataRetentionDays);
        Assert.False(viewModel.Form.AutoCleanupAbandonedData);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public async Task LoadAsync_ReportsExpectedStorageFailure()
    {
        var store = new FakeSettingsStore { LoadFailure = new IOException("disk unavailable") };
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);

        await viewModel.LoadAsync();

        Assert.Contains("Could not load saved settings", viewModel.SettingsStatus);
        Assert.Contains("disk unavailable", viewModel.SettingsStatus);
    }

    [Fact]
    public async Task SaveSettingsAsync_PersistsValidatedSettingsAndAppliesThem()
    {
        using var directory = new TemporaryDirectory();
        var store = new FakeSettingsStore();
        ServerSettings? applied = null;
        var viewModel = new SettingsViewModel(settings => applied = settings, _ => { }, store);
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.Password = "secret";
        viewModel.Form.Username = "account";
        viewModel.Form.ArchivePasswords = "first\nsecond";
        viewModel.Form.DownloadPath = directory.Path;

        var result = await viewModel.SaveSettingsAsync();

        Assert.True(result);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal("account", store.Settings.Username);
        Assert.Equal("secret", store.Password);
        Assert.Equal("first\nsecond", store.ArchivePasswords);
        Assert.Same(store.Settings, applied);
        Assert.Empty(viewModel.SettingsStatus);
    }

    [Fact]
    public async Task SaveSettingsAsync_ReportsExpectedStorageFailure()
    {
        using var directory = new TemporaryDirectory();
        var store = new FakeSettingsStore { SaveFailure = new IOException("disk full") };
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.DownloadPath = directory.Path;

        var result = await viewModel.SaveSettingsAsync();

        Assert.False(result);
        Assert.Contains("Could not save settings", viewModel.SettingsStatus);
        Assert.Contains("disk full", viewModel.SettingsStatus);
    }

    [Fact]
    public async Task TryBuildSettings_NormalizesValidFormValues()
    {
        using var directory = new TemporaryDirectory();
        var store = new FakeSettingsStore();
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);
        viewModel.Form.ServerName = "  news.example.test  ";
        viewModel.Form.Port = "563";
        viewModel.Form.Username = "account";
        viewModel.Form.Password = "secret";
        viewModel.Form.UseTls = false;
        viewModel.Form.DownloadPath = Path.Combine(directory.Path, "downloads");
        viewModel.Form.ConnectionsPerDownload = "6";
        viewModel.Form.MaxServerConnections = "12";
        viewModel.Form.SimultaneousDownloads = "3";
        viewModel.Form.MaxDownloadSpeedKilobytesPerSecond = "512";
        viewModel.Form.UseDownloadSchedule = true;
        viewModel.Form.DownloadScheduleStart = "20:30";
        viewModel.Form.DownloadScheduleEnd = "06:45";
        viewModel.Form.ShowCompletionNotifications = false;
        viewModel.Form.AutoResumeInterruptedDownloads = false;
        viewModel.Form.AutoExtractRar = true;
        viewModel.Form.MaxTransientArticleRetries = "4";
        viewModel.Form.RetryBackoffBaseSeconds = "3";
        viewModel.Form.AutoCleanupAbandonedData = true;
        viewModel.Form.AbandonedDataRetentionDays = "21";
        viewModel.Form.Par2ExecutablePath = " tools\\par2.exe ";

        var isValid = viewModel.TryBuildSettings(out var settings, out var error);

        Assert.True(isValid, error);
        Assert.Equal("news.example.test", settings.Host);
        Assert.Equal(563, settings.Port);
        Assert.Equal("account", settings.Username);
        Assert.False(settings.UseTls);
        Assert.Equal(Path.GetFullPath(Path.Combine(directory.Path, "downloads")), settings.DownloadPath);
        Assert.Equal(6, settings.ConnectionsPerDownload);
        Assert.Equal(12, settings.MaxServerConnections);
        Assert.Equal(3, settings.MaxSimultaneousDownloads);
        Assert.Equal(512, settings.MaxDownloadSpeedKilobytesPerSecond);
        Assert.True(settings.UseDownloadSchedule);
        Assert.Equal("20:30", settings.DownloadScheduleStart);
        Assert.Equal("06:45", settings.DownloadScheduleEnd);
        Assert.False(settings.ShowCompletionNotifications);
        Assert.False(settings.AutoResumeInterruptedDownloads);
        Assert.True(settings.AutoExtractRar);
        Assert.Equal(4, settings.MaxTransientArticleRetries);
        Assert.Equal(3, settings.RetryBackoffBaseSeconds);
        Assert.True(settings.AutoCleanupAbandonedData);
        Assert.Equal(21, settings.AbandonedDataRetentionDays);
        Assert.Equal("tools\\par2.exe", settings.Par2ExecutablePath);
        Assert.Equal(0, settings.VerifiedFileRetentionDays);
        await viewModel.FlushPendingSaveAsync();
    }

    [Fact]
    public async Task TryBuildSettings_AutoResumesByDefaultAndLeavesRarExtractionOptIn()
    {
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetValidConnectionSettings(viewModel.Form);

        Assert.True(viewModel.TryBuildSettings(out var settings, out var error), error);

        Assert.True(settings.AutoResumeInterruptedDownloads);
        Assert.False(settings.AutoExtractRar);
        Assert.Equal(2, settings.MaxTransientArticleRetries);
        Assert.Equal(1, settings.RetryBackoffBaseSeconds);
        Assert.False(settings.AutoCleanupAbandonedData);
        Assert.Equal(30, settings.AbandonedDataRetentionDays);
        await viewModel.FlushPendingSaveAsync();
    }

    [Theory]
    [InlineData("Port", "0", "Port must be between")]
    [InlineData("Port", "65536", "Port must be between")]
    [InlineData("Port", "abc", "Port must be between")]
    [InlineData("ConnectionsPerDownload", "33", "Connections per download")]
    [InlineData("MaxServerConnections", "0", "Maximum server connections")]
    [InlineData("SimultaneousDownloads", "17", "Simultaneous downloads")]
    [InlineData("MaxTransientArticleRetries", "-1", "Maximum transient article retries")]
    [InlineData("MaxTransientArticleRetries", "11", "Maximum transient article retries")]
    [InlineData("RetryBackoffBaseSeconds", "-1", "Initial retry backoff")]
    [InlineData("RetryBackoffBaseSeconds", "61", "Initial retry backoff")]
    [InlineData("MaxDownloadSpeedKilobytesPerSecond", "-1", "Maximum download speed")]
    [InlineData("MaxDownloadSpeedKilobytesPerSecond", "1000001", "Maximum download speed")]
    [InlineData("VerifiedFileRetentionDays", "-1", "Verified-file retention")]
    [InlineData("VerifiedFileRetentionDays", "3651", "Verified-file retention")]
    [InlineData("AbandonedDataRetentionDays", "0", "Abandoned-data retention")]
    [InlineData("AbandonedDataRetentionDays", "3651", "Abandoned-data retention")]
    public async Task TryBuildSettings_ReportsOutOfRangeNumericFields(
        string field,
        string value,
        string expectedError)
    {
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetFormField(viewModel.Form, field, value);

        Assert.False(viewModel.TryBuildSettings(out _, out var error));
        Assert.Contains(expectedError, error, StringComparison.Ordinal);
        await viewModel.FlushPendingSaveAsync();
    }

    [Theory]
    [InlineData("9:00", "17:00", "24-hour HH:mm")]
    [InlineData("09:00", "09:00", "must be different")]
    public async Task TryBuildSettings_ValidatesAnEnabledDownloadSchedule(
        string start,
        string end,
        string expectedError)
    {
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.UseDownloadSchedule = true;
        viewModel.Form.DownloadScheduleStart = start;
        viewModel.Form.DownloadScheduleEnd = end;

        Assert.False(viewModel.TryBuildSettings(out _, out var error));
        Assert.Contains(expectedError, error, StringComparison.Ordinal);
        await viewModel.FlushPendingSaveAsync();
    }

    [Fact]
    public async Task TryBuildSettings_RequiresServerAndCredentialPair()
    {
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.ServerName = "";

        Assert.False(viewModel.TryBuildSettings(out _, out var serverError));
        Assert.Contains("server name", serverError, StringComparison.OrdinalIgnoreCase);

        viewModel.Form.ServerName = "news.example.test";
        viewModel.Form.Username = "account";
        Assert.False(viewModel.TryBuildSettings(out _, out var passwordError));
        Assert.Contains("both", passwordError, StringComparison.OrdinalIgnoreCase);
        await viewModel.FlushPendingSaveAsync();
    }

    [Theory]
    [InlineData("host")]
    [InlineData("user")]
    [InlineData("password")]
    public async Task TryBuildSettings_RejectsLineBreaksInConnectionFields(string field)
    {
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.ServerName = "news.example.test";
        switch (field)
        {
            case "host":
                viewModel.Form.ServerName = "news.example.test\r\nARTICLE <injected>";
                break;
            case "user":
                viewModel.Form.Username = "account\nAUTHINFO PASS injected";
                viewModel.Form.Password = "secret";
                break;
            case "password":
                viewModel.Form.Username = "account";
                viewModel.Form.Password = "secret\r\nQUIT";
                break;
        }

        Assert.False(viewModel.TryBuildSettings(out _, out var error));
        Assert.Contains(
            field == "host" ? "server name" : "line breaks",
            error,
            StringComparison.OrdinalIgnoreCase);
        await viewModel.FlushPendingSaveAsync();
    }

    [Fact]
    public async Task TestConnectionCommand_ValidatesServerAndInvalidatesAfterConnectionChange()
    {
        await using var server = new LocalNntpServer(async (testServer, stream, _, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            while (await testServer.ReadCommandAsync(reader, cancellationToken) is not null)
            {
            }
        });
        var store = new FakeSettingsStore();
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.ServerName = "127.0.0.1";
        viewModel.Form.Port = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        viewModel.Form.UseTls = false;
        await viewModel.FlushPendingSaveAsync();

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasValidatedServer, viewModel.ConnectionTestDetails);
        Assert.Equal("Connection successful.", viewModel.ConnectionTestMessage);
        Assert.Equal(1, viewModel.ConnectionTestCount);
        Assert.Equal(1, viewModel.SuccessfulConnectionTestCount);

        viewModel.Form.ServerName = "different.example.test";

        Assert.Null(viewModel.ConnectionTestSucceeded);
        Assert.False(viewModel.HasValidatedServer);
        Assert.Equal(0, viewModel.ConnectionTestCount);
        Assert.Equal(0, viewModel.SuccessfulConnectionTestCount);
        Assert.Contains("Test the connection again", viewModel.ConnectionTestMessage);
        await viewModel.FlushPendingSaveAsync();
        Assert.Equal(0, store.Settings.ConnectionTestCount);
        Assert.Equal(0, store.Settings.SuccessfulConnectionTestCount);
    }

    [Fact]
    public async Task TestConnectionCommand_LeavesServerUnvalidatedAfterRejectedGreeting()
    {
        await using var server = new LocalNntpServer(
            async (testServer, stream, _, cancellationToken) =>
            {
                using var reader = LocalNntpServer.CreateReader(stream);
                while (await testServer.ReadCommandAsync(reader, cancellationToken) is not null)
                {
                }
            },
            greeting: "502 access denied");
        var store = new FakeSettingsStore();
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, store);
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.ServerName = "127.0.0.1";
        viewModel.Form.Port = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        viewModel.Form.UseTls = false;
        await viewModel.FlushPendingSaveAsync();

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasValidatedServer);
        Assert.False(viewModel.ConnectionTestSucceeded);
        Assert.Contains("Connection failed", viewModel.ConnectionTestMessage);
        Assert.Equal(1, viewModel.ConnectionTestCount);
        Assert.Equal(0, viewModel.SuccessfulConnectionTestCount);
        await viewModel.FlushPendingSaveAsync();
        Assert.Equal(1, store.Settings.ConnectionTestCount);
        Assert.Equal(0, store.Settings.SuccessfulConnectionTestCount);
    }

    [Fact]
    public async Task GetArchivePasswords_SplitsAcrossAllCommonLineEndings()
    {
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        viewModel.Form.ArchivePasswords = "first\r\nsecond\nthird\rfourth";

        Assert.Equal(new[] { "first", "second", "third", "fourth" }, viewModel.GetArchivePasswords());
        await viewModel.FlushPendingSaveAsync();
    }

    private static void SetValidConnectionSettings(SettingsForm form)
    {
        form.ServerName = "news.example.test";
        form.Port = "563";
        form.DownloadPath = Path.GetTempPath();
        form.ConnectionsPerDownload = "4";
        form.MaxServerConnections = "8";
        form.SimultaneousDownloads = "2";
    }

    private static void SetFormField(SettingsForm form, string field, string value)
    {
        SetValidConnectionSettings(form);
        form.ServerName = "news.example.test";
        switch (field)
        {
            case "Port":
                form.Port = value;
                break;
            case "ConnectionsPerDownload":
                form.ConnectionsPerDownload = value;
                break;
            case "MaxServerConnections":
                form.MaxServerConnections = value;
                break;
            case "SimultaneousDownloads":
                form.SimultaneousDownloads = value;
                break;
            case "MaxTransientArticleRetries":
                form.MaxTransientArticleRetries = value;
                break;
            case "RetryBackoffBaseSeconds":
                form.RetryBackoffBaseSeconds = value;
                break;
            case "MaxDownloadSpeedKilobytesPerSecond":
                form.MaxDownloadSpeedKilobytesPerSecond = value;
                break;
            case "AbandonedDataRetentionDays":
                form.AbandonedDataRetentionDays = value;
                break;
            case "VerifiedFileRetentionDays":
                form.VerifiedFileRetentionDays = value;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field));
        }
    }
}
