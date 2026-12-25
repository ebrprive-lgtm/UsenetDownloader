using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.UI;
using UsenetDownloader.Services;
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

    private async void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = $"UsenetDownloader-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add("ZIP archive", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.SettingsWindowHandle);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await MainViewModel.ExportDiagnosticsAsync(file.Path);
            MainViewModel.ReportMainStatus(
                "Diagnostics bundle exported. Review it before sharing to ensure it contains no information you want to keep private.");
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or COMException)
        {
            MainViewModel.ReportMainStatus($"Could not export diagnostics: {exception.Message}");
        }
    }

    private async void OnPreviewAbandonedDataCleanupClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(
                ViewModel.Form.AbandonedDataRetentionDays,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var minimumAgeDays)
            || minimumAgeDays is < 1 or > 3650)
        {
            ViewModel.ReportStatus("Abandoned-data retention must be between 1 and 3650 days.");
            return;
        }

        try
        {
            var preview = await MainViewModel.PreviewAbandonedDataCleanupAsync(minimumAgeDays);
            var content = new StringBuilder();
            content.AppendLine($"Folders older than {minimumAgeDays:N0} day(s). Nothing is deleted until you choose Remove.");
            content.AppendLine();
            if (preview.Candidates.Count == 0)
            {
                content.AppendLine("No abandoned temporary or resume folders were found.");
            }
            else
            {
                var totalSize = preview.Candidates.Aggregate(
                    0L,
                    static (total, candidate) => total > long.MaxValue - candidate.SizeBytes
                        ? long.MaxValue
                        : total + candidate.SizeBytes);
                content.AppendLine($"{preview.Candidates.Count:N0} folder(s), {FormatDataSize(totalSize)}:");
                content.AppendLine();
                foreach (var candidate in preview.Candidates)
                {
                    content.AppendLine($"{candidate.Kind} - {FormatDataSize(candidate.SizeBytes)}, {candidate.FileCount:N0} file(s), last modified {candidate.LastModifiedUtc.ToLocalTime():g}");
                    content.AppendLine(candidate.Path);
                    content.AppendLine();
                }
            }

            if (preview.Warnings.Count > 0)
            {
                content.AppendLine("Some folders could not be inspected:");
                foreach (var warning in preview.Warnings)
                {
                    content.AppendLine($"- {warning}");
                }
            }

            var hasCandidates = preview.Candidates.Count > 0;
            var dialog = new ContentDialog
            {
                Title = "Abandoned-data cleanup preview",
                Content = new ScrollViewer
                {
                    Content = new TextBlock
                    {
                        Text = content.ToString(),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    },
                    MaxHeight = 500,
                    MaxWidth = 720,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                PrimaryButtonText = hasCandidates ? $"Remove {preview.Candidates.Count:N0} folder(s)" : "",
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await MainViewModel.CleanupAbandonedDataAsync(
                    minimumAgeDays,
                    preview.Candidates.Select(candidate => candidate.Path));
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or InvalidOperationException)
        {
            ViewModel.ReportStatus($"Could not preview abandoned-data cleanup: {exception.Message}");
        }
    }

    private static string FormatDataSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:0.##} {units[unitIndex]}";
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
