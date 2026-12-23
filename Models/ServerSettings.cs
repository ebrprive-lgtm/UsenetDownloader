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
    public string Par2ExecutablePath { get; set; } = "par2.exe";
}
