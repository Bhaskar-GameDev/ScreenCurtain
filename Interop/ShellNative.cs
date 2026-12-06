using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ScreenCurtain.Interop;

/// <summary>
/// Windows API calls for looking at other programs' windows (which one is in front, titles,
/// owning program) and for the desktop helpers (desktop icons, taskbar auto-hide).
/// </summary>
internal static class ShellNative
{
    // ----- Finding and inspecting windows -----
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    /// <summary>Returns the id of the thread that owns the window; the process id comes back in lpdwProcessId.</summary>
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    /// <summary>WNDENUMPROC. Return true to continue with the next window.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    /// <summary>The window's title, or "" when it has none. Never throws.</summary>
    public static string GetWindowTitle(IntPtr hWnd)
    {
        try
        {
            int length = GetWindowTextLength(hWnd);
            if (length <= 0)
            {
                return "";
            }

            // Very long titles are cut: nobody needs more than this to recognize a window.
            var buffer = new StringBuilder(Math.Min(length, 1023) + 1);
            int copied = GetWindowText(hWnd, buffer, buffer.Capacity);
            return copied > 0 ? buffer.ToString() : "";
        }
        catch
        {
            return "";
        }
    }

    // ----- Showing and hiding a window -----
    public const int SW_HIDE = 0;

    /// <summary>Show without giving the window the keyboard focus.</summary>
    public const int SW_SHOWNA = 8;

    /// <summary>The return value is the PREVIOUS visibility, not success or failure.</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    // ----- Taskbar (app bar) state -----
    public const uint ABM_GETSTATE = 0x00000004;
    public const uint ABM_SETSTATE = 0x0000000A;
    public const int ABS_AUTOHIDE = 0x1;
    public const int ABS_ALWAYSONTOP = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary>APPBARDATA (36 bytes in a 32-bit process, 48 bytes in a 64-bit process).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    public static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    // ----- "A setting changed" broadcast -----
    public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
    public const uint WM_SETTINGCHANGE = 0x001A;

    /// <summary>
    /// Posts a message to other windows without waiting for them (so a hung program cannot
    /// freeze ScreenCurtain). Only pass plain numbers, never pointers.
    /// </summary>
    [DllImport("user32.dll", EntryPoint = "SendNotifyMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam);
}
