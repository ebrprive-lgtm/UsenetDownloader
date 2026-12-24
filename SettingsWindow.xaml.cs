using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using UsenetDownloader.Services;

namespace UsenetDownloader;

public sealed partial class SettingsWindow : Window
{
    private readonly WindowPlacementTracker _placementTracker;
    private readonly WindowDragController _dragController;

    public SettingsWindow()
    {
        InitializeComponent();
        _dragController = new WindowDragController(this);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }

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

    private void OnDragRegionPointerPressed(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerPressed(sender, e);

    private void OnDragRegionPointerMoved(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerMoved(sender, e);

    private void OnDragRegionPointerReleased(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerReleased(sender, e);

    private void OnDragRegionPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerCaptureLost(sender, e);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
