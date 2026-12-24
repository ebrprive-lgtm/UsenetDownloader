using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

    public MainPageViewModel ViewModel => App.MainViewModel;

    public MainPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.LoadAsync();
    }

    private async void OnBrowseNzbClick(object sender, RoutedEventArgs e)
    {
        ViewModel.NotifyAddNzbAttempt();
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".nzb");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);

        try
        {
            var files = await picker.PickMultipleFilesAsync();
            await ViewModel.AddNzbFilesAsync(files.Select(file => file.Path));
        }
        catch (COMException exception)
        {
            ViewModel.ReportMainStatus($"Could not open the NZB picker: {exception.Message}");
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        App.OpenSettingsWindow();

    private async void OnOpenDownloadFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ViewModel.DownloadPath);
            var folder = await StorageFolder.GetFolderFromPathAsync(ViewModel.DownloadPath);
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

        if (entry.IsActive)
        {
            entry.Cancel();
        }
        else
        {
            ViewModel.RemoveDownload(entry);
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
        if (string.Equals(Path.GetExtension(path), ".rar", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var extraction = await _rarExtractionService.TryExtractAsync(
                    path,
                    Path.GetFileNameWithoutExtension(entry.Name),
                    ViewModel.GetArchivePasswords());
                extractionFailure = extraction.FailureReason;
                if (extraction.OutputDirectory is { } outputDirectory)
                {
                    try
                    {
                        var folder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
                        if (await Launcher.LaunchFolderAsync(folder))
                        {
                            CleanupArchiveFiles(entry);
                            return;
                        }

                        extractionFailure = $"The files were extracted to '{outputDirectory}', but Windows could not open the folder.";
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or COMException)
                    {
                        extractionFailure = $"The files were extracted to '{outputDirectory}', but the folder could not be opened: {exception.Message}";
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
            }
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (await Launcher.LaunchFileAsync(file))
            {
                CleanupArchiveFiles(entry);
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
            ViewModel.ReportMainStatus($"Could not remove some archive files: {string.Join(" ", failures)}");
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
                queued = await ViewModel.AddNzbFilesAsync(imports);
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
