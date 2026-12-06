using System;
using System.Runtime.InteropServices;

namespace ScreenCurtain.Interop;

/// <summary>
/// The few Windows functions the dashboard window needs: a dark title bar, and bringing the
/// window back from the taskbar. Every helper here swallows failures (they are only cosmetic).
/// </summary>
internal static class UiNative
{
    // Tells Windows to draw the title bar of a window in dark colors (Windows 10 2004 and later).
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    // The same switch had this number on Windows 10 versions 1809 to 1909.
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

    private const int SW_RESTORE = 9;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// Makes the title bar of a window dark or light. Returns false when Windows refused
    /// (old Windows 10 versions): the title bar then simply keeps its normal look.
    /// </summary>
    public static bool TrySetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            int value = dark ? 1 : 0;
            int result = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
            if (result != 0)
            {
                result = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref value, sizeof(int));
            }

            return result == 0;
        }
        catch (Exception)
        {
            return false; // dwmapi.dll or the function is missing: nothing to do
        }
    }

    /// <summary>
    /// Asks Windows to draw the window frame again, so a title bar color change shows at once
    /// (without this, Windows 10 only repaints the title bar the next time the window is activated).
    /// </summary>
    public static void RedrawFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch (Exception)
        {
            // cosmetic only
        }
    }

    /// <summary>
    /// If the window is minimized, brings it back to the size it had before (normal or maximized).
    /// Returns false when that did not work, so the caller can fall back to its own way.
    /// </summary>
    public static bool RestoreIfMinimized(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SW_RESTORE);
            }

            return !IsIconic(hwnd);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Asks Windows to put the window in front of the other programs (Windows may refuse; that is fine).</summary>
    public static void BringToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            SetForegroundWindow(hwnd);
        }
        catch (Exception)
        {
            // cosmetic only
        }
    }
}
