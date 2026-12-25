using System.Runtime.InteropServices;
using System.Security;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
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
        if (!string.IsNullOrWhiteSpace(App.UpdateStartupError))
        {
            ViewModel.ReportMainStatus(App.UpdateStartupError);
        }

        await ViewModel.LoadAsync();
        await ViewModel.CheckForUpdatesAsync();
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.AvailableUpdate is { } release)
        {
            await DownloadAndInstallUpdateAsync(release);
        }
    }

    private async void OnVersionTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if ((InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down)
            == CoreVirtualKeyStates.Down)
        {
            try
            {
                var latestRelease = await ViewModel.GetLatestReleaseForUpdateAsync();
                await DownloadAndInstallUpdateAsync(latestRelease);
            }
            catch (Exception exception) when (exception is HttpRequestException
                or OperationCanceledException
                or InvalidDataException
                or JsonException)
            {
                ViewModel.ReportMainStatus($"Could not check GitHub for updates: {exception.Message}");
            }

            return;
        }

        try
        {
            using var stream = typeof(MainPage).Assembly.GetManifestResourceStream("UsenetDownloader.CHANGELOG.md")
                ?? throw new InvalidOperationException("The embedded changelog resource is missing.");
            using var reader = new StreamReader(stream);
            var dialog = new ContentDialog
            {
                Title = "Changelog",
                Content = CreateChangelogContent(reader.ReadToEnd()),
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            ViewModel.ReportMainStatus($"Could not display the changelog: {exception.Message}");
        }
    }

    private static ScrollViewer CreateChangelogContent(string markdown)
    {
        var content = new StackPanel { Spacing = 4 };
        foreach (var line in markdown.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                content.Children.Add(new Border { Height = 6 });
                continue;
            }

            var text = line.Trim();
            var headingLevel = text.TakeWhile(character => character == '#').Count();
            var isHeading = headingLevel is > 0 and <= 3
                && text.Length > headingLevel
                && text[headingLevel] == ' ';
            var isBullet = text.StartsWith("- ", StringComparison.Ordinal);
            var textBlock = new TextBlock
            {
                Text = isHeading
                    ? text[(headingLevel + 1)..]
                    : isBullet ? $"• {text[2..]}" : text,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };

            if (isHeading)
            {
                textBlock.FontSize = headingLevel switch
                {
                    1 => 24,
                    2 => 20,
                    _ => 16
                };
                textBlock.FontWeight = FontWeights.SemiBold;
                textBlock.Margin = new Thickness(0, headingLevel == 1 ? 8 : 12, 0, 4);
            }
            else if (isBullet)
            {
                textBlock.Margin = new Thickness(12, 1, 0, 1);
            }

            content.Children.Add(textBlock);
        }

        return new ScrollViewer
        {
            Content = content,
            MaxHeight = 560,
            MaxWidth = 720,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private async Task DownloadAndInstallUpdateAsync(GitHubRelease release)
    {
        var progressText = new TextBlock
        {
            Text = "Preparing the update download...",
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            IsIndeterminate = true
        };
        var dialog = new ContentDialog
        {
            Title = $"Downloading update v{release.Version}",
            Content = new StackPanel
            {
                Spacing = 12,
                Children = { progressText, progressBar }
            },
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        using var cancellation = new CancellationTokenSource();
        var progress = new DispatcherProgress<UpdateDownloadProgress>(
            App.DispatcherQueue,
            downloadProgress =>
        {
            progressBar.IsIndeterminate = false;
            progressBar.Value = downloadProgress.TotalBytes == 0
                ? 0
                : 100d * downloadProgress.BytesDownloaded / downloadProgress.TotalBytes;
            progressText.Text =
                $"{FormatUpdateBytes(downloadProgress.BytesDownloaded)} of {FormatUpdateBytes(downloadProgress.TotalBytes)}";
        });
        var downloadTask = ViewModel.DownloadUpdateAsync(release, progress, cancellation.Token);
        var dialogTask = dialog.ShowAsync().AsTask();
        await Task.WhenAny(downloadTask, dialogTask);

        if (dialogTask.IsCompleted)
        {
            cancellation.Cancel();
            try
            {
                var stagedExecutable = await downloadTask;
                File.Delete(stagedExecutable);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (IsExpectedUpdateFailure(exception))
            {
                ViewModel.ReportMainStatus($"Could not cancel the update download: {exception.Message}");
            }

            return;
        }

        string executablePath;
        try
        {
            executablePath = await downloadTask;
        }
        catch (OperationCanceledException)
        {
            dialog.Hide();
            await dialogTask;
            return;
        }
        catch (Exception exception) when (IsExpectedUpdateFailure(exception))
        {
            progressText.Text = $"Update download failed: {exception.Message}";
            progressBar.IsIndeterminate = false;
            dialog.CloseButtonText = "Close";
            ViewModel.ReportMainStatus($"Could not download the update: {exception.Message}");
            await dialogTask;
            return;
        }

        try
        {
            ViewModel.SaveDownloadHistory();
            progressText.Text = "Download verified. Starting the updated application...";
            progressBar.IsIndeterminate = false;
            progressBar.Value = 100;
            dialog.CloseButtonText = null;
            await new UpdateLauncherService().LaunchUpdatedExecutableAsync(executablePath);
        }
        catch (Exception exception) when (IsExpectedUpdateFailure(exception))
        {
            progressText.Text = $"The update downloaded, but could not be started: {exception.Message}";
            progressBar.IsIndeterminate = false;
            dialog.CloseButtonText = "Close";
            ViewModel.ReportMainStatus($"Could not start the update: {exception.Message}");
            await dialogTask;
            return;
        }

        progressText.Text = "Update ready. Restarting the application...";
        await Task.Delay(500);
        dialog.Hide();
        await dialogTask;
        App.Window.Close();
    }

    private static string FormatUpdateBytes(long bytes) =>
        $"{bytes / (1024d * 1024d):N1} MB";

    private static bool IsExpectedUpdateFailure(Exception exception) =>
        exception is HttpRequestException
            or IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or OperationCanceledException
            or Win32Exception
            or InvalidOperationException
            or ArgumentException
            or SecurityException
            or COMException
            or JsonException
            or TimeoutException;

    private sealed class DispatcherProgress<T>(
        Microsoft.UI.Dispatching.DispatcherQueue dispatcher,
        Action<T> callback) : IProgress<T>
    {
        public void Report(T value) =>
            dispatcher.TryEnqueue(() => callback(value));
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

    private async void OnRemoveRelatedFilesClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadEntry entry }
            || !entry.CanRemoveRelatedFiles)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Remove related files?",
            Content = "This permanently deletes this NZB's downloaded output files, extracted folders, and saved retry data that are under the current download folder. The original NZB and download card will be kept. Files outside that folder will not be deleted.",
            PrimaryButtonText = "Remove files",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary
            || !ViewModel.Downloads.Contains(entry))
        {
            return;
        }

        try
        {
            await ViewModel.RemoveRelatedFilesAsync(entry);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or InvalidOperationException)
        {
            ViewModel.ReportMainStatus($"Could not remove related files: {exception.Message}");
        }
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

    private void OnPauseAllDownloadsClick(object sender, RoutedEventArgs e) =>
        ViewModel.PauseAllDownloads();

    private void OnResumeAllDownloadsClick(object sender, RoutedEventArgs e) =>
        ViewModel.ResumeAllDownloads();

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

    private void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearCompletedHistory();
    }

    private void OnDismissMainStatusClick(object sender, RoutedEventArgs e) =>
        ViewModel.ClearMainStatus();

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

        if (entry.Status == "Extracting")
        {
            ViewModel.ReportMainStatus("Wait for automatic RAR extraction to finish before opening its output.");
            return;
        }

        if (entry.GetRunnableOutputDirectory() is { } extractedDirectory)
        {
            try
            {
                var extractedFolder = await StorageFolder.GetFolderFromPathAsync(extractedDirectory);
                if (await Launcher.LaunchFolderAsync(extractedFolder))
                {
                    if (entry.IsSuccessful && !entry.HasWarnings)
                    {
                        CleanupArchiveFiles(entry, archivesSuccessfullyExtracted: true);
                    }
                }
                else
                {
                    ViewModel.ReportMainStatus("Windows could not open the extracted folder.");
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or COMException)
            {
                ViewModel.ReportMainStatus($"Could not open the extracted folder: {exception.Message}");
            }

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
        var rarExtractionSucceeded = false;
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
                    if (status.StartsWith("Skipped incomplete", StringComparison.Ordinal)
                        || string.Equals(status, lastLoggedRarProgress, StringComparison.Ordinal))
                    {
                        return;
                    }

                    lastLoggedRarProgress = status;
                    ViewModel.LogDownloadEvent(entry, $"{archiveName}: {status}");
                    }));
                extractionFailure = extraction.FailureReason;
                rarExtractionSucceeded = extraction.OutputDirectory is not null
                    && string.IsNullOrWhiteSpace(extraction.FailureReason);
                entry.SetExtractionFailure(
                    rarExtractionSucceeded ? "" : extraction.FailureReason);
                preserveArchiveFiles = !string.IsNullOrWhiteSpace(extractionFailure);
                if (extraction.OutputDirectory is { } outputDirectory)
                {
                    entry.AddExtractedDirectory(outputDirectory);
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
                                CleanupArchiveFiles(entry, archivesSuccessfullyExtracted: true);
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
                entry.SetExtractionFailure(exception.Message);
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

    private void CleanupArchiveFiles(DownloadEntry entry, bool archivesSuccessfullyExtracted = false)
    {
        if (!entry.IsSuccessful)
        {
            return;
        }

        if (ViewModel.VerifiedFileRetentionDays > 0)
        {
            if (archivesSuccessfullyExtracted)
            {
                var archivePaths = entry.OutputPaths
                    .Where(MainPageViewModel.IsRarArchiveFile)
                    .ToArray();
                var downloadRoot = archivePaths.Length == 0
                    ? ""
                    : Path.GetDirectoryName(archivePaths[0]) ?? "";
                if (archivePaths.Length > 0 && !string.IsNullOrWhiteSpace(downloadRoot))
                {
                    ViewModel.ScheduleVerifiedFileCleanup(
                        entry,
                        archivePaths,
                        downloadRoot,
                        ViewModel.VerifiedFileRetentionDays);
                }
            }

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
