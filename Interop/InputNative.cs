using System;
using System.Runtime.InteropServices;

namespace ScreenCurtain.Interop;

/// <summary>
/// Windows API calls for the triggers: the mouse side-button hook, "is this key still held",
/// "which window is in front" notifications and "how long has the user been idle".
/// </summary>
internal static class InputNative
{
    // ----- Low-level mouse hook -----
    public const int WH_MOUSE_LL = 14;
    public const int WM_XBUTTONDOWN = 0x020B;
    public const int WM_XBUTTONUP = 0x020C;

    /// <summary>Value in the high word of MSLLHOOKSTRUCT.mouseData: first side button ("Button 4", usually Back).</summary>
    public const int XBUTTON1 = 1;

    /// <summary>Second side button ("Button 5", usually Forward).</summary>
    public const int XBUTTON2 = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>What Windows hands to a low-level mouse hook (lParam points to one of these).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    /// <summary>HOOKPROC. Return a non-zero value to swallow the event, otherwise the result of CallNextHookEx.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    // ----- Keyboard state -----

    /// <summary>The top bit (0x8000) of the result is set while the key is physically held down.</summary>
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    // ----- Foreground window notifications -----
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    /// <summary>WINEVENTPROC. With WINEVENT_OUTOFCONTEXT it is called on the thread that installed the hook.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate void WinEventProc(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    // ----- Idle time -----
    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO
    {
        public uint cbSize;

        /// <summary>Tick count (same clock as GetTickCount) of the last keyboard or mouse input.</summary>
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>Milliseconds since Windows started (wraps around after about 49 days).</summary>
    [DllImport("kernel32.dll")]
    public static extern uint GetTickCount();

    /// <summary>
    /// Milliseconds since the last keyboard or mouse input anywhere in this Windows session,
    /// or -1 when Windows could not tell.
    /// </summary>
    public static long GetIdleMilliseconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info))
        {
            return -1;
        }

        // Unsigned subtraction stays correct when the tick counter wraps around.
        return unchecked(GetTickCount() - info.dwTime);
    }
}
