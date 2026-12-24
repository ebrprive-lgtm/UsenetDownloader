using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace UsenetDownloader.Services;

public sealed class WindowPlacementTracker : IDisposable
{
    private static readonly object StoreLock = new();
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UsenetDownloader",
        "window-placements.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static Dictionary<string, WindowPlacement>? _placements;

    private readonly AppWindow _appWindow;
    private readonly string _key;
    private readonly DispatcherQueueTimer _saveTimer;
    private WindowPlacement _lastRestoredPlacement;
    private bool _disposed;

    public (PointInt32 Position, SizeInt32 Size) LastRestoredBounds =>
        (new PointInt32(_lastRestoredPlacement.X, _lastRestoredPlacement.Y),
            new SizeInt32(_lastRestoredPlacement.Width, _lastRestoredPlacement.Height));

    private WindowPlacementTracker(AppWindow appWindow, string key, WindowPlacement initialPlacement)
    {
        _appWindow = appWindow;
        _key = key;
        _lastRestoredPlacement = initialPlacement;
        _saveTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(500);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += OnSaveTimerTick;
        _appWindow.Changed += OnAppWindowChanged;
        SaveCurrentPlacement();
    }

    public static WindowPlacementTracker Attach(
        Window window,
        string key,
        int defaultWidth,
        int defaultHeight,
        int minimumWidth,
        int minimumHeight)
    {
        var appWindow = window.AppWindow;
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var minWidth = Math.Min(minimumWidth, workArea.Width);
        var minHeight = Math.Min(minimumHeight, workArea.Height);
        var placement = LoadPlacement(key);
        var width = Math.Clamp(placement?.Width ?? defaultWidth, minWidth, workArea.Width);
        var height = Math.Clamp(placement?.Height ?? defaultHeight, minHeight, workArea.Height);
        var x = placement is null
            ? workArea.X + (workArea.Width - width) / 2
            : Math.Clamp(placement.X, workArea.X, workArea.X + workArea.Width - width);
        var y = placement is null
            ? workArea.Y + (workArea.Height - height) / 2
            : Math.Clamp(placement.Y, workArea.Y, workArea.Y + workArea.Height - height);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = minWidth;
            presenter.PreferredMinimumHeight = minHeight;
        }

        appWindow.Resize(new SizeInt32(width, height));
        appWindow.Move(new PointInt32(x, y));
        return new WindowPlacementTracker(appWindow, key, new WindowPlacement(x, y, width, height));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _saveTimer.Stop();
        SaveCurrentPlacement();
        _saveTimer.Tick -= OnSaveTimerTick;
        _appWindow.Changed -= OnAppWindowChanged;
    }

    private static WindowPlacement? LoadPlacement(string key)
    {
        lock (StoreLock)
        {
            try
            {
                _placements ??= File.Exists(StorePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, WindowPlacement>>(
                        File.ReadAllText(StorePath),
                        JsonOptions) ?? []
                    : [];
                return _placements.GetValueOrDefault(key);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or JsonException)
            {
                Trace.TraceError($"Could not load window placement: {exception}");
                _placements = [];
                return null;
            }
        }
    }

    private static void SavePlacement(string key, WindowPlacement placement)
    {
        lock (StoreLock)
        {
            try
            {
                _placements ??= [];
                _placements[key] = placement;
                var directory = Path.GetDirectoryName(StorePath)
                    ?? throw new InvalidOperationException("Could not determine the window-state directory.");
                Directory.CreateDirectory(directory);
                File.WriteAllText(StorePath, JsonSerializer.Serialize(_placements, JsonOptions));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or JsonException)
            {
                Trace.TraceError($"Could not save window placement: {exception}");
            }
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if ((args.DidPositionChange || args.DidSizeChange) && IsRestored())
        {
            var position = _appWindow.Position;
            var size = _appWindow.Size;
            _lastRestoredPlacement = new WindowPlacement(position.X, position.Y, size.Width, size.Height);
            _saveTimer.Stop();
            _saveTimer.Start();
        }
    }

    private void OnSaveTimerTick(DispatcherQueueTimer sender, object args)
    {
        _saveTimer.Stop();
        SaveCurrentPlacement();
    }

    private void SaveCurrentPlacement()
    {
        SavePlacement(_key, _lastRestoredPlacement);
    }

    private bool IsRestored() =>
        _appWindow.Presenter is OverlappedPresenter presenter
        && presenter.State == OverlappedPresenterState.Restored;

    private sealed record WindowPlacement(int X, int Y, int Width, int Height);
}
