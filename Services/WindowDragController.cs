using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.UI.Input;

namespace UsenetDownloader.Services;

public sealed class WindowDragController
{
    private const int DragThreshold = 2;
    private readonly Window _window;
    private uint? _pointerId;
    private PointInt32 _startCursorPosition;
    private PointInt32 _startWindowPosition;

    public WindowDragController(Window window) => _window = window;

    public void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement dragRegion
            || !e.GetCurrentPoint(dragRegion).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pointerId = e.Pointer.PointerId;
        _startCursorPosition = GetCursorPosition();
        _startWindowPosition = _window.AppWindow.Position;
        dragRegion.CapturePointer(e.Pointer);
    }

    public void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId != e.Pointer.PointerId
            || sender is not UIElement dragRegion)
        {
            return;
        }

        if (!e.GetCurrentPoint(dragRegion).Properties.IsLeftButtonPressed)
        {
            EndDrag(dragRegion, e.Pointer);
            return;
        }

        var cursorPosition = GetCursorPosition();
        var deltaX = cursorPosition.X - _startCursorPosition.X;
        var deltaY = cursorPosition.Y - _startCursorPosition.Y;
        if (Math.Abs(deltaX) < DragThreshold && Math.Abs(deltaY) < DragThreshold)
        {
            return;
        }

        _window.AppWindow.Move(new PointInt32(
            _startWindowPosition.X + deltaX,
            _startWindowPosition.Y + deltaY));
        e.Handled = true;
    }

    public void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId == e.Pointer.PointerId && sender is UIElement dragRegion)
        {
            EndDrag(dragRegion, e.Pointer);
        }
    }

    public void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId == e.Pointer.PointerId)
        {
            _pointerId = null;
        }
    }

    private void EndDrag(UIElement dragRegion, Pointer pointer)
    {
        _pointerId = null;
        dragRegion.ReleasePointerCapture(pointer);
    }

    private static PointInt32 GetCursorPosition()
    {
        if (!GetCursorPos(out var position))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }

        return new PointInt32(position.X, position.Y);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint point);
}
