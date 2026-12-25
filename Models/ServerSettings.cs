namespace UsenetDownloader.Models;

public sealed class ServerSettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 563;
    public string Username { get; set; } = "";
    public bool UseTls { get; set; } = true;
    public string DownloadPath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UsenetDownloads");
    public int ConnectionsPerDownload { get; set; } = 4;
    public int MaxServerConnections { get; set; } = 8;
    public int MaxSimultaneousDownloads { get; set; } = 2;
    public int MaxTransientArticleRetries { get; set; } = 2;
    public int RetryBackoffBaseSeconds { get; set; } = 1;
    public bool AutoCleanupAbandonedData { get; set; }
    public int AbandonedDataRetentionDays { get; set; } = 30;
    public int MaxDownloadSpeedKilobytesPerSecond { get; set; }
    public bool UseDownloadSchedule { get; set; }
    public string DownloadScheduleStart { get; set; } = "22:00";
    public string DownloadScheduleEnd { get; set; } = "07:00";
    public bool ShowCompletionNotifications { get; set; } = true;
    public bool AutoResumeInterruptedDownloads { get; set; } = true;
    public bool AutoExtractRar { get; set; }
    public string Par2ExecutablePath { get; set; } = "par2.exe";
    public int VerifiedFileRetentionDays { get; set; }
    public int ConnectionTestCount { get; set; }
    public int SuccessfulConnectionTestCount { get; set; }
}
