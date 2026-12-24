using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using UsenetDownloader.Services;

namespace UsenetDownloader;

public sealed partial class MainWindow : Window
{
    private readonly WindowPlacementTracker _placementTracker;
    private (Windows.Graphics.PointInt32 Position, Windows.Graphics.SizeInt32 Size, bool WasMaximized)? _windowedState;

    public MainWindow()
    {
        InitializeComponent();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }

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

    public void ToggleFullScreen()
    {
        if (AppWindow.Presenter is FullScreenPresenter)
        {
            RestoreWindowed();
            return;
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            var bounds = presenter.State == OverlappedPresenterState.Restored
                ? (Position: AppWindow.Position, Size: AppWindow.Size)
                : _placementTracker.LastRestoredBounds;
            _windowedState = (
                bounds.Position,
                bounds.Size,
                presenter.State == OverlappedPresenterState.Maximized);
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
    }

    private void RestoreWindowed()
    {
        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            throw new InvalidOperationException("Could not restore the main window presenter.");
        }

        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        presenter.PreferredMinimumWidth = Math.Min(820, workArea.Width);
        presenter.PreferredMinimumHeight = Math.Min(560, workArea.Height);
        var state = _windowedState ?? (
            _placementTracker.LastRestoredBounds.Position,
            _placementTracker.LastRestoredBounds.Size,
            false);
        AppWindow.Move(state.Position);
        AppWindow.Resize(state.Size);
        if (state.WasMaximized)
        {
            presenter.Maximize();
        }

        _windowedState = null;
    }
}
