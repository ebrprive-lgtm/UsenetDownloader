using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using UsenetDownloader.Models;
using UsenetDownloader.Services;
using UsenetDownloader.ViewModels;

namespace UsenetDownloader;

public sealed partial class MainPage : Page
{
    private readonly NzbArchiveImportService _nzbArchiveImportService = new();
    private readonly RarExtractionService _rarExtractionService = new();
    private WindowDragController? _windowDragController;

    public MainPageViewModel ViewModel => App.MainViewModel;

    public MainPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _windowDragController = new WindowDragController(App.Window);
        await ViewModel.LoadAsync();
        await ViewModel.CheckForUpdatesAsync();
    }

    private async void OnBrowseNzbClick(object sender, RoutedEventArgs e)
    {
        ViewModel.NotifyAddNzbAttempt();
        if (!ViewModel.HasValidatedServer)
        {
            return;
        }

        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".nzb");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);

        try
        {
            var files = await picker.PickMultipleFilesAsync();
            await ViewModel.AddNzbFilesAsync(files.Select(file => file.Path), ConfirmDiskSpaceWarningAsync);
        }
        catch (COMException exception)
        {
            ViewModel.ReportMainStatus($"Could not open the NZB picker: {exception.Message}");
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        App.OpenSettingsWindow();

    private void OnCloseApplicationClick(object sender, RoutedEventArgs e) =>
        App.Window.Close();

    private void OnWindowDragRegionPointerPressed(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerPressed(sender, e);

    private void OnWindowDragRegionPointerMoved(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerMoved(sender, e);

    private void OnWindowDragRegionPointerReleased(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerReleased(sender, e);

    private void OnWindowDragRegionPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerCaptureLost(sender, e);

    private void OnWindowDragRegionDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (App.Window is MainWindow mainWindow)
        {
            mainWindow.ToggleFullScreen();
        }

        e.Handled = true;
    }

    private void OnQueueDragRegionPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsInteractiveQueueSource(e.OriginalSource as DependencyObject)
            && _windowDragController is not null)
        {
            _windowDragController.OnPointerPressed(sender, e);
        }
    }

    private void OnQueueDragRegionPointerMoved(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerMoved(sender, e);

    private void OnQueueDragRegionPointerReleased(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerReleased(sender, e);

    private void OnQueueDragRegionPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _windowDragController?.OnPointerCaptureLost(sender, e);

    private bool IsInteractiveQueueSource(DependencyObject? source)
    {
        while (source is not null && source != QueueDragRegion)
        {
            if (source is ButtonBase
                or PasswordBox
                or ScrollBar
                or Slider)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private async void OnOpenDownloadFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ViewModel.Settings.Form.DownloadPath);
            var folder = await StorageFolder.GetFolderFromPathAsync(ViewModel.Settings.Form.DownloadPath);
            if (!await Launcher.LaunchFolderAsync(folder))
            {
                ViewModel.ReportMainStatus("Windows could not open the download folder.");
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or COMException)
        {
            ViewModel.ReportMainStatus($"Could not open the download folder: {exception.Message}");
        }
    }

    private void OnRemoveDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadEntry entry })
        {
            return;
        }

        ViewModel.CancelOrRemoveDownload(entry);
    }

    private void OnPauseDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadEntry entry }
            && entry.Pause())
        {
            ViewModel.LogDownloadEvent(entry, "Download paused.");
        }
    }

    private void OnResumeDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadEntry entry }
            && entry.Resume())
        {
            ViewModel.LogDownloadEvent(entry, "Download resumed.");
        }
    }

    private void OnMoveDownloadUpClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadEntry entry })
        {
            ViewModel.MoveQueuedDownload(entry, -1);
        }
    }

    private void OnMoveDownloadDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadEntry entry })
        {
            ViewModel.MoveQueuedDownload(entry, 1);
        }
    }

    private async void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasHistoryToClear)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Clear download history?",
            Content = "This removes finished, failed, and cancelled cards and their logs. Downloaded files will not be deleted.",
            PrimaryButtonText = "Clear history",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ClearCompletedHistory();
        }
    }

    private async Task<bool> ConfirmDiskSpaceWarningAsync(string warning)
    {
        var dialog = new ContentDialog
        {
            Title = "Disk space warning",
            Content = $"{warning}{Environment.NewLine}{Environment.NewLine}Continue anyway?",
            PrimaryButtonText = "Continue anyway",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void OnDownloadLogClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadEntry entry })
        {
            return;
        }

        App.OpenDownloadLogWindow(entry);
    }

    private async void OnRetryDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadEntry entry })
        {
            await ViewModel.RetryDownloadAsync(entry);
        }
    }

    private async void OnRunDownloadClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadEntry entry })
        {
            return;
        }

        var path = entry.GetRunnableOutputPath();
        if (path is null)
        {
            ViewModel.ReportMainStatus("No downloaded file is available to open.");
            return;
        }

        if (string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            ViewModel.ReportMainStatus("Executable downloads are not opened for security reasons.");
            return;
        }

        string? extractionFailure = null;
        var preserveArchiveFiles = false;
        if (string.Equals(Path.GetExtension(path), ".rar", StringComparison.OrdinalIgnoreCase))
        {
            var archiveName = Path.GetFileName(path);
            ViewModel.LogDownloadEvent(entry, $"RAR extraction started: {archiveName}");
            try
            {
                var lastLoggedRarProgress = "";
                var extraction = await _rarExtractionService.TryExtractAsync(
                    path,
                    Path.GetFileNameWithoutExtension(entry.Name),
                    ViewModel.Settings.GetArchivePasswords(),
                    progress: new Progress<string>(status =>
                    {
                    if (status.StartsWith("Skipped incomplete RAR entry:", StringComparison.Ordinal)
                        || string.Equals(status, lastLoggedRarProgress, StringComparison.Ordinal))
                    {
                        return;
                    }

                    lastLoggedRarProgress = status;
                    ViewModel.LogDownloadEvent(entry, $"{archiveName}: {status}");
                    }));
                extractionFailure = extraction.FailureReason;
                preserveArchiveFiles = !string.IsNullOrWhiteSpace(extractionFailure);
                if (extraction.OutputDirectory is { } outputDirectory)
                {
                    ViewModel.LogDownloadEvent(
                    entry,
                    $"RAR extraction completed: {archiveName} to {Path.GetFileName(outputDirectory)}");
                    if (!string.IsNullOrWhiteSpace(extractionFailure))
                    {
                    preserveArchiveFiles = true;
                        ViewModel.ReportMainStatus(
                            $"Some archive entries could not be extracted:{Environment.NewLine}{extractionFailure}");
                        ViewModel.LogDownloadEvent(
                            entry,
                            $"RAR extraction warning for {archiveName}: {extractionFailure}");
                    }

                    try
                    {
                        var folder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
                        if (await Launcher.LaunchFolderAsync(folder))
                        {
                            if (!preserveArchiveFiles)
                            {
                                CleanupArchiveFiles(entry);
                            }

                            return;
                        }

                        extractionFailure = $"The files were extracted to '{outputDirectory}', but Windows could not open the folder.";
                        ViewModel.LogDownloadEvent(entry, $"Could not open extracted folder for {archiveName}.");
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or COMException)
                    {
                        extractionFailure = $"The files were extracted to '{outputDirectory}', but the folder could not be opened: {exception.Message}";
                        ViewModel.LogDownloadEvent(
                            entry,
                            $"Could not open extracted folder for {archiveName}: {exception.Message}");
                    }
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException
                or NotSupportedException
                or COMException)
            {
                extractionFailure = exception.Message;
                preserveArchiveFiles = true;
            }

            if (!string.IsNullOrWhiteSpace(extractionFailure))
            {
                ViewModel.LogDownloadEvent(entry, $"RAR extraction issue for {archiveName}: {extractionFailure}");
            }
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (await Launcher.LaunchFileAsync(file))
            {
                ViewModel.LogDownloadEvent(entry, $"Opened downloaded file: {Path.GetFileName(path)}");
                if (string.Equals(Path.GetExtension(path), ".rar", StringComparison.OrdinalIgnoreCase))
                {
                    if (preserveArchiveFiles)
                    {
                        ViewModel.ReportMainStatus(
                            $"Built-in extraction could not complete. The archive was opened with the default app and the archive files were kept. {extractionFailure}");
                    }
                }

                if (!preserveArchiveFiles)
                {
                    CleanupArchiveFiles(entry);
                }
            }
            else
            {
                var message = $"Windows could not find an app to open {Path.GetFileName(path)}.";
                if (!string.IsNullOrWhiteSpace(extractionFailure))
                {
                    message = $"Could not extract {Path.GetFileName(path)}: {extractionFailure} {message}";
                }

                ViewModel.ReportMainStatus(message);
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or COMException)
        {
            var message = $"Could not open {Path.GetFileName(path)}: {exception.Message}";
            if (!string.IsNullOrWhiteSpace(extractionFailure))
            {
                message = $"Could not extract {Path.GetFileName(path)}: {extractionFailure} {message}";
            }

            ViewModel.ReportMainStatus(message);
        }
    }

    private void CleanupArchiveFiles(DownloadEntry entry)
    {
        if (!entry.IsSuccessful)
        {
            return;
        }

        var failures = new List<string>();
        var removedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in entry.OutputPaths
            .Where(IsArchiveOrRecoveryFile)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                removedPaths.Add(path);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                failures.Add($"{Path.GetFileName(path)}: {exception.Message}");
            }
        }

        if (removedPaths.Count > 0)
        {
            entry.OutputPaths = entry.OutputPaths
                .Where(path => !removedPaths.Contains(path))
                .ToArray();
        }

        if (failures.Count > 0)
        {
            var message = $"Could not remove some archive files: {string.Join(" ", failures)}";
            ViewModel.ReportMainStatus(message);
            ViewModel.LogDownloadEvent(entry, message);
        }
    }

    private static bool IsArchiveOrRecoveryFile(string path)
    {
        var extension = Path.GetExtension(path);
        return string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".par", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".par2", StringComparison.OrdinalIgnoreCase)
            || (extension.Length == 4
                && extension[1] is 'r' or 'R'
                && char.IsAsciiDigit(extension[2])
                && char.IsAsciiDigit(extension[3]));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var imports = new List<NzbImportFile>();
            foreach (var file in items.OfType<StorageFile>())
            {
                var extension = Path.GetExtension(file.Name);
                if (string.Equals(extension, ".nzb", StringComparison.OrdinalIgnoreCase))
                {
                    imports.Add(new NzbImportFile(file.Path, file.Name, TemporaryDirectory: null));
                }
                else if (string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var extractedFiles = await _nzbArchiveImportService.ExtractNzbsAsync(file.Path);
                        if (extractedFiles.Count == 0)
                        {
                            ViewModel.ReportMainStatus($"No NZB files were found in {file.Name}.");
                            continue;
                        }

                        imports.AddRange(extractedFiles);
                    }
                    catch (Exception exception) when (exception is IOException
                        or InvalidDataException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException)
                    {
                        ViewModel.ReportMainStatus($"Could not import {file.Name}: {exception.Message}");
                    }
                }
            }

            var queued = false;
            try
            {
                queued = await ViewModel.AddNzbFilesAsync(imports, ConfirmDiskSpaceWarningAsync);
            }
            finally
            {
                if (!queued)
                {
                    try
                    {
                        NzbArchiveImportService.CleanupStagedFiles(imports);
                    }
                    catch (IOException exception)
                    {
                        ViewModel.ReportMainStatus(exception.Message);
                    }
                }
            }
        }
        catch (COMException exception)
        {
            ViewModel.ReportMainStatus($"Could not read the dropped files: {exception.Message}");
        }
    }
}
