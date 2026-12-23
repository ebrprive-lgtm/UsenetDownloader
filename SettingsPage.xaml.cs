using System.Runtime.InteropServices;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using Windows.UI;
using UsenetDownloader.ViewModels;

namespace UsenetDownloader;

public sealed partial class SettingsPage : Page
{
    private Brush _neutralConnectionStatusBrush = null!;

    public MainPageViewModel ViewModel => App.MainViewModel;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _neutralConnectionStatusBrush = ConnectionStatusText.Foreground;
        PasswordEditor.Password = ViewModel.Password;
        UpdateConnectionStatusColor();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainPageViewModel.ConnectionTestSucceeded))
        {
            App.DispatcherQueue.TryEnqueue(UpdateConnectionStatusColor);
        }
        else if (e.PropertyName == nameof(MainPageViewModel.Password))
        {
            App.DispatcherQueue.TryEnqueue(() =>
            {
                if (PasswordEditor.Password != ViewModel.Password)
                {
                    PasswordEditor.Password = ViewModel.Password;
                }
            });
        }
    }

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
        ViewModel.SetPassword(PasswordEditor.Password);

    private async void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.SettingsWindowHandle);

        try
        {
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                ViewModel.SetDownloadPath(folder.Path);
            }
        }
        catch (COMException exception)
        {
            ViewModel.ReportStatus($"Could not open the folder picker: {exception.Message}");
        }
    }

    private async void OnBrowsePar2ExecutableClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.SettingsWindowHandle);

        try
        {
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                ViewModel.SetPar2ExecutablePath(file.Path);
            }
        }
        catch (COMException exception)
        {
            ViewModel.ReportStatus($"Could not open the PAR2 executable picker: {exception.Message}");
        }
    }
}
