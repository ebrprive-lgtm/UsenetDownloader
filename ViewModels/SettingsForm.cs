using CommunityToolkit.Mvvm.ComponentModel;

namespace UsenetDownloader.ViewModels;

public partial class SettingsForm : ObservableObject
{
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
        set => SetProperty(ref _par2ExecutablePath, value);
    }
}
