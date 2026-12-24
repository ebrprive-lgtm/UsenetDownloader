using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using UsenetDownloader.Models;
using UsenetDownloader.Services;
using Windows.ApplicationModel.DataTransfer;

namespace UsenetDownloader;

public sealed partial class DownloadLogWindow : Window
{
    private readonly WindowPlacementTracker _placementTracker;
    private readonly WindowDragController _dragController;
    private DownloadEntry? _download;

    public DownloadLogWindow(DownloadEntry download)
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
            "download-log",
            defaultWidth: 1200,
            defaultHeight: 760,
            minimumWidth: 900,
            minimumHeight: 520);
        Closed += OnClosed;
        SetDownload(download);
    }

    public void SetDownload(DownloadEntry download)
    {
        if (_download is not null)
        {
            _download.LogEntries.CollectionChanged -= OnLogEntriesChanged;
        }

        _download = download;
        _download.LogEntries.CollectionChanged += OnLogEntriesChanged;
        HeaderText.Text = $"Download log - {_download.Name}";
        LogList.ItemsSource = _download.LogEntries;
        UpdateLogVisibility();
        ScrollToLatestLog();
    }

    private void OnLogEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateLogVisibility();
        ScrollToLatestLog();
    }

    private void UpdateLogVisibility()
    {
        var hasEntries = _download is not null && _download.LogEntries.Count > 0;
        LogList.Visibility = hasEntries ? Visibility.Visible : Visibility.Collapsed;
        EmptyLogText.Visibility = hasEntries ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ScrollToLatestLog()
    {
        if (_download?.LogEntries.FirstOrDefault() is { } latestEntry)
        {
            LogList.ScrollIntoView(latestEntry);
        }
    }

    private void OnDragRegionPointerPressed(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerPressed(sender, e);

    private void OnDragRegionPointerMoved(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerMoved(sender, e);

    private void OnDragRegionPointerReleased(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerReleased(sender, e);

    private void OnDragRegionPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _dragController.OnPointerCaptureLost(sender, e);

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_download is null || _download.LogEntries.Count == 0)
        {
            CopyStatusText.Text = "No log entries to copy.";
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(string.Join(Environment.NewLine, _download.LogEntries.Reverse()));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            CopyStatusText.Text = "Copied.";
        }
        catch (COMException exception)
        {
            CopyStatusText.Text = $"Could not copy: {exception.Message}";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object sender, WindowEventArgs e)
    {
        if (_download is not null)
        {
            _download.LogEntries.CollectionChanged -= OnLogEntriesChanged;
            _download = null;
        }

        _placementTracker.Dispose();
    }
}
