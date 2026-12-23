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
            ViewModel.ReportStatus($"Could not open the NZB picker: {exception.Message}");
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
                ViewModel.ReportStatus("Windows could not open the download folder.");
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or COMException)
        {
            ViewModel.ReportStatus($"Could not open the download folder: {exception.Message}");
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
            ViewModel.ReportStatus("No downloaded file is available to open.");
            return;
        }

        if (string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            ViewModel.ReportStatus("Executable downloads are not opened for security reasons.");
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!await Launcher.LaunchFileAsync(file))
            {
                ViewModel.ReportStatus($"Windows could not find an app to open {Path.GetFileName(path)}.");
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or COMException)
        {
            ViewModel.ReportStatus($"Could not open {Path.GetFileName(path)}: {exception.Message}");
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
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
                            ViewModel.ReportStatus($"No NZB files were found in {file.Name}.");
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
                        ViewModel.ReportStatus($"Could not import {file.Name}: {exception.Message}");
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
                        ViewModel.ReportStatus(exception.Message);
                    }
                }
            }
        }
        catch (COMException exception)
        {
            ViewModel.ReportStatus($"Could not read the dropped files: {exception.Message}");
        }
    }
}
