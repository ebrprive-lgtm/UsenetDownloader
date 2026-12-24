using UsenetDownloader.Models;
using UsenetDownloader.Services;
using UsenetDownloader.ViewModels;

namespace UsenetDownloader.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task LoadAsync_AppliesSavedSettingsWithoutSchedulingAnAutomaticSave()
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
                MaxDownloadSpeedKilobytesPerSecond = 512,
                UseDownloadSchedule = true,
                DownloadScheduleStart = "20:30",
                DownloadScheduleEnd = "06:45",
                ShowCompletionNotifications = false,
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
        Assert.Equal("512", viewModel.Form.MaxDownloadSpeedKilobytesPerSecond);
        Assert.True(viewModel.Form.UseDownloadSchedule);
        Assert.Equal("20:30", viewModel.Form.DownloadScheduleStart);
        Assert.Equal("06:45", viewModel.Form.DownloadScheduleEnd);
        Assert.False(viewModel.Form.ShowCompletionNotifications);
        Assert.Equal("par2-custom.exe", viewModel.Form.Par2ExecutablePath);
        Assert.Same(store.Settings, applied);
        Assert.Equal(0, store.SaveCount);
        Assert.True(viewModel.HasValidatedServer, viewModel.ConnectionTestDetails);
        Assert.Equal("Connection successful.", viewModel.ConnectionTestMessage);
        Assert.Equal(new[] { "AUTHINFO USER account", "AUTHINFO PASS secret" }, server.Commands.ToArray());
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
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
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
        Assert.Equal("tools\\par2.exe", settings.Par2ExecutablePath);
        await viewModel.FlushPendingSaveAsync();
    }

    [Theory]
    [InlineData("Port", "0", "Port must be between")]
    [InlineData("Port", "65536", "Port must be between")]
    [InlineData("Port", "abc", "Port must be between")]
    [InlineData("ConnectionsPerDownload", "33", "Connections per download")]
    [InlineData("MaxServerConnections", "0", "Maximum server connections")]
    [InlineData("SimultaneousDownloads", "17", "Simultaneous downloads")]
    [InlineData("MaxDownloadSpeedKilobytesPerSecond", "-1", "Maximum download speed")]
    [InlineData("MaxDownloadSpeedKilobytesPerSecond", "1000001", "Maximum download speed")]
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
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.ServerName = "127.0.0.1";
        viewModel.Form.Port = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        viewModel.Form.UseTls = false;
        await viewModel.FlushPendingSaveAsync();

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasValidatedServer, viewModel.ConnectionTestDetails);
        Assert.Equal("Connection successful.", viewModel.ConnectionTestMessage);

        viewModel.Form.ServerName = "different.example.test";

        Assert.Null(viewModel.ConnectionTestSucceeded);
        Assert.False(viewModel.HasValidatedServer);
        Assert.Contains("Test the connection again", viewModel.ConnectionTestMessage);
        await viewModel.FlushPendingSaveAsync();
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
        var viewModel = new SettingsViewModel(_ => { }, _ => { }, new FakeSettingsStore());
        SetValidConnectionSettings(viewModel.Form);
        viewModel.Form.ServerName = "127.0.0.1";
        viewModel.Form.Port = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        viewModel.Form.UseTls = false;
        await viewModel.FlushPendingSaveAsync();

        await viewModel.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasValidatedServer);
        Assert.False(viewModel.ConnectionTestSucceeded);
        Assert.Contains("Connection failed", viewModel.ConnectionTestMessage);
        await viewModel.FlushPendingSaveAsync();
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
            case "MaxDownloadSpeedKilobytesPerSecond":
                form.MaxDownloadSpeedKilobytesPerSecond = value;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field));
        }
    }
}
