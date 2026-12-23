using Microsoft.UI.Xaml;
using UsenetDownloader.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace UsenetDownloader;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly WindowPlacementTracker _placementTracker;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");
        _placementTracker = WindowPlacementTracker.Attach(
            this,
            "main",
            defaultWidth: 1150,
            defaultHeight: 780,
            minimumWidth: 820,
            minimumHeight: 560);
        Closed += (_, _) => _placementTracker.Dispose();

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
    }
}
