using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenCurtain.Interop;
using ScreenCurtain.Services;

namespace ScreenCurtain.Views;

/// <summary>
/// One region mask in Mode 1: a small borderless window that permanently covers a rectangle of
/// the real screen (for example the taskbar). It stays on top, never takes the keyboard focus,
/// and mouse clicks go straight through it to whatever is underneath.
/// </summary>
public partial class MaskOverlayWindow : Window
{
    private IntPtr _hwnd;
    private bool _allowClose;
    private int _x;
    private int _y;
    private int _width = 1;
    private int _height = 1;

    public MaskOverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;

        // TRANSPARENT: mouse clicks pass through.  NOACTIVATE: never takes focus.  TOOLWINDOW: not in Alt+Tab.
        long style = NativeMethods.GetWindowStyleEx(_hwnd);
        NativeMethods.SetWindowStyleEx(_hwnd,
            style | CaptureNative.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW);
    }

    /// <summary>What the mask shows: a picture stretched over it, or (picture = null) a plain color.</summary>
    public void SetAppearance(Brush color, ImageSource? picture)
    {
        ColorLayer.Background = color;
        Picture.Source = picture;
        Picture.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Where the mask sits, in real screen pixels. Takes effect with the next <see cref="ShowMask"/>.</summary>
    public void SetBounds(int x, int y, int width, int height)
    {
        _x = x;
        _y = y;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
    }

    /// <summary>
    /// Shows the mask at its place (or moves it there). With <paramref name="raise"/> it is also
    /// put back on top of the other always-on-top windows; without, its place in the window
    /// order is left alone (used while the full curtain is down and has to stay in front).
    /// </summary>
    public void ShowMask(bool raise)
    {
        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (IsVisible)
        {
            if (!IsInPlace())
            {
                MoveIntoPlace(raise);
            }
            else if (raise)
            {
                KeepOnTop();
            }
            return;
        }

        MoveIntoPlace(true); // position first, so it never flashes up in the wrong place
        Show();
        MoveIntoPlace(true);
    }

    public void HideMask()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    /// <summary>Called now and then while the mask is visible: back to the top, and back in place if it was moved.</summary>
    public void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible)
        {
            return;
        }

        if (!IsInPlace())
        {
            MoveIntoPlace(true);
            return;
        }

        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public void CloseForGood()
    {
        _allowClose = true;
        Close();
    }

    /// <summary>
    /// Places the window in real pixels. Windows may resize it once when it lands on a monitor
    /// with different scaling, so the result is checked and the move repeated until it is exact.
    /// </summary>
    private void MoveIntoPlace(bool raise)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        uint flags = raise
            ? NativeMethods.SWP_NOACTIVATE
            : NativeMethods.SWP_NOACTIVATE | CaptureNative.SWP_NOZORDER;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, _x, _y, _width, _height, flags);
            if (IsInPlace())
            {
                return;
            }
        }

        Log.Warn("A mask could not be placed exactly.");
    }

    private bool IsInPlace()
    {
        return NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT rect)
               && rect.Left == _x
               && rect.Top == _y
               && rect.Right - rect.Left == _width
               && rect.Bottom - rect.Top == _height;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // A mask is only ever closed by the app itself (and always at exit).
        if (!_allowClose && !App.IsExiting)
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }
}
