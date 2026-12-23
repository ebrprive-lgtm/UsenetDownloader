using Microsoft.UI.Xaml;
using UsenetDownloader.Services;

namespace UsenetDownloader;

public sealed partial class SettingsWindow : Window
{
    private readonly WindowPlacementTracker _placementTracker;

    public SettingsWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");
        _placementTracker = WindowPlacementTracker.Attach(
            this,
            "settings",
            defaultWidth: 720,
            defaultHeight: 900,
            minimumWidth: 600,
            minimumHeight: 640);
        Closed += (_, _) => _placementTracker.Dispose();

        SettingsFrame.Navigate(typeof(SettingsPage));
    }
}
