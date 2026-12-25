using Microsoft.UI.Xaml;
using UsenetDownloader.Models;
using UsenetDownloader.Services;
using UsenetDownloader.ViewModels;

namespace UsenetDownloader;

public partial class App : Application
{
    /// <summary>
    /// The main application window. Use <c>App.Window</c> from any class that needs
    /// the window reference (for dialogs, pickers, interop, etc.).
    /// </summary>
    public static Window Window { get; private set; } = null!;

    /// <summary>
    /// The UI thread dispatcher. Use <c>App.DispatcherQueue</c> to marshal calls
    /// to the UI thread. Fully qualified to avoid CS0104 ambiguity with
    /// <see cref="Windows.System.DispatcherQueue"/>.
    /// </summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    public static MainPageViewModel MainViewModel { get; } = new();

    public static SettingsWindow? SettingsWindow { get; private set; }

    public static DownloadLogWindow? DownloadLogWindow { get; private set; }

    public static string? UpdateStartupError { get; private set; }

    /// <summary>
    /// The native window handle (HWND). Use for file pickers,
    /// <c>DataTransferManager</c>, and any WinRT interop that requires
    /// <c>InitializeWithWindow</c>.
    /// </summary>
    public static nint WindowHandle =>
        WinRT.Interop.WindowNative.GetWindowHandle(Window);

    public static nint SettingsWindowHandle =>
        SettingsWindow is null
            ? WindowHandle
            : WinRT.Interop.WindowNative.GetWindowHandle(SettingsWindow);

    public static void OpenSettingsWindow()
    {
        if (SettingsWindow is not null)
        {
            SettingsWindow.Activate();
            return;
        }

        SettingsWindow = new SettingsWindow();
        SettingsWindow.Closed += (_, _) => SettingsWindow = null;
        SettingsWindow.Activate();
    }

    public static void OpenDownloadLogWindow(DownloadEntry entry)
    {
        if (DownloadLogWindow is not null)
        {
            DownloadLogWindow.SetDownload(entry);
            DownloadLogWindow.Activate();
            return;
        }

        DownloadLogWindow = new DownloadLogWindow(entry);
        DownloadLogWindow.Closed += (_, _) => DownloadLogWindow = null;
        DownloadLogWindow.Activate();
    }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        var currentVersion = typeof(App).Assembly.GetName().Version
            ?? throw new InvalidOperationException("The application assembly version is not defined.");
        currentVersion = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(currentVersion.Build, 0));
        try
        {
            if (new UpdateLauncherService().TryLaunchNewerCachedUpdate(currentVersion))
            {
                Exit();
                return;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or InvalidOperationException
            or ArgumentException
            or System.Security.SecurityException
            or System.Runtime.InteropServices.COMException
            or TimeoutException)
        {
            UpdateStartupError = $"Could not start the downloaded update: {exception.Message}";
        }

        Window = new MainWindow();
        Window.Closed += (_, _) =>
        {
            MainViewModel.SaveDownloadHistory();
            SettingsWindow?.Close();
            DownloadLogWindow?.Close();
        };
        Window.Activate();
    }
}
