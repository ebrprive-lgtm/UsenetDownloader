using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.UI;
using UsenetDownloader.ViewModels;

namespace UsenetDownloader;

public sealed partial class SettingsPage : Page
{
    private readonly (UIElement Panel, SettingsCategory Category)[] _categoryPanels;
    private Brush _neutralConnectionStatusBrush = null!;

    public SettingsViewModel ViewModel => App.MainViewModel.Settings;

    public MainPageViewModel MainViewModel => App.MainViewModel;

    public SettingsPage()
    {
        InitializeComponent();
        _categoryPanels =
        [
            (ServerPanel, SettingsCategory.Server),
            (DownloadsPanel, SettingsCategory.Downloads),
            (ArchivePanel, SettingsCategory.Archive),
            (Par2Panel, SettingsCategory.Par2),
            (LoggingPanel, SettingsCategory.Logging)
        ];
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Form.PropertyChanged += OnFormPropertyChanged;
        _neutralConnectionStatusBrush = ConnectionStatusText.Foreground;
        PasswordEditor.Password = ViewModel.Form.Password;
        if (CategoryList.SelectedItem is null)
        {
            CategoryList.SelectedIndex = 0;
        }

        UpdateCategoryPanels();
        UpdateSettingsContentHeight(SettingsScrollViewer.ActualHeight);
        UpdateConnectionStatusColor();
    }

    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Form.PropertyChanged -= OnFormPropertyChanged;
        await ViewModel.FlushPendingSaveAsync();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ConnectionTestSucceeded))
        {
            App.DispatcherQueue.TryEnqueue(UpdateConnectionStatusColor);
        }
        else if (e.PropertyName == nameof(SettingsViewModel.SettingsStatus))
        {
            App.DispatcherQueue.TryEnqueue(UpdateSettingsStatusVisibility);
        }
    }

    private void OnFormPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsForm.Password))
        {
            App.DispatcherQueue.TryEnqueue(() =>
            {
                if (PasswordEditor.Password != ViewModel.Form.Password)
                {
                    PasswordEditor.Password = ViewModel.Form.Password;
                }
            });
        }
    }

    private void OnCategorySelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateCategoryPanels();

    private void UpdateCategoryPanels()
    {
        var selectedCategory = (CategoryList.SelectedItem as ListViewItem)?.Tag is SettingsCategory category
            ? category
            : (SettingsCategory?)null;

        foreach (var (panel, panelCategory) in _categoryPanels)
        {
            panel.Visibility = panelCategory == selectedCategory ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateSettingsStatusVisibility();
    }

    private void UpdateSettingsStatusVisibility()
    {
        var isLoggingCategory = (CategoryList.SelectedItem as ListViewItem)?.Tag is SettingsCategory.Logging;
        SettingsStatusText.Visibility = !isLoggingCategory && ViewModel.HasSettingsStatus
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnSettingsScrollViewerSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateSettingsContentHeight(e.NewSize.Height);

    private void UpdateSettingsContentHeight(double height) =>
        SettingsContentBorder.MinHeight = Math.Max(0, height);

    private void UpdateConnectionStatusColor()
    {
        ConnectionStatusText.Foreground = ViewModel.ConnectionTestSucceeded switch
        {
            true => new SolidColorBrush(Color.FromArgb(255, 0, 128, 0)),
            false => new SolidColorBrush(Color.FromArgb(255, 196, 43, 28)),
            _ => _neutralConnectionStatusBrush
        };
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) =>
        ViewModel.Form.Password = PasswordEditor.Password;

    private void OnClearLogClick(object sender, RoutedEventArgs e) =>
        MainViewModel.ClearLog();

    private async void OnCopyLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(MainViewModel.GetLogText());
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (COMException exception)
        {
            var dialog = new ContentDialog
            {
                Title = "Could not copy the log",
                Content = exception.Message,
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }
    }

    private async void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.SettingsWindowHandle);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                ViewModel.Form.DownloadPath = folder.Path;
            }
        }
        catch (COMException exception)
        {
            ViewModel.ReportStatus($"Could not open the folder picker: {exception.Message}");
        }
    }

    private async void OnBrowsePar2ExecutableClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.SettingsWindowHandle);

            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                ViewModel.Form.Par2ExecutablePath = file.Path;
            }
        }
        catch (COMException exception)
        {
            ViewModel.ReportStatus($"Could not open the PAR2 executable picker: {exception.Message}");
        }
    }
}
