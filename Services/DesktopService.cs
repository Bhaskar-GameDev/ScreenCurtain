using System;
using System.Runtime.InteropServices;
using ScreenCurtain.Interop;

namespace ScreenCurtain.Services;

/// <summary>
/// The two one-click desktop helpers: hide / show the desktop icons, and switch the taskbar's
/// "automatically hide" setting. Hiding the icons is temporary (it lasts until they are shown
/// again, or until Windows Explorer restarts); icons this app hid are shown again when it exits.
/// Taskbar auto-hide is the normal Windows setting and stays as the user left it.
/// </summary>
public sealed class DesktopService : IDesktopService, IDisposable
{
    private readonly AppServices _services;
    private bool _iconsHiddenByUs;

    public DesktopService(AppServices services)
    {
        _services = services;
    }

    // ------------------------------------------------------------------ desktop icons

    public bool AreDesktopIconsVisible()
    {
        try
        {
            IntPtr icons = FindDesktopIconList();

            // If the icon list cannot be found we cannot hide anything either: report the normal state.
            return icons == IntPtr.Zero || ShellNative.IsWindowVisible(icons);
        }
        catch (Exception ex)
        {
            Log.Error("Could not check the desktop icons.", ex);
            return true;
        }
    }

    public bool SetDesktopIconsVisible(bool visible)
    {
        try
        {
            IntPtr icons = FindDesktopIconList();
            if (icons == IntPtr.Zero)
            {
                Log.Warn("The desktop icon list was not found.");
                return false;
            }

            ShellNative.ShowWindow(icons, visible ? ShellNative.SW_SHOWNA : ShellNative.SW_HIDE);

            bool ok = ShellNative.IsWindowVisible(icons) == visible;
            if (ok)
            {
                _iconsHiddenByUs = !visible;
            }
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("Could not change the desktop icons.", ex);
            return false;
        }
    }

    /// <summary>
    /// The list control that draws the desktop icons. It lives inside a window of class
    /// "SHELLDLL_DefView", which sits under "Progman" or, once Windows has rearranged the
    /// desktop (wallpaper slideshow, Win+Tab), under one of the "WorkerW" windows.
    /// </summary>
    private static IntPtr FindDesktopIconList()
    {
        IntPtr defView = IntPtr.Zero;

        IntPtr progman = ShellNative.FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            defView = ShellNative.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        }

        if (defView == IntPtr.Zero)
        {
            IntPtr worker = IntPtr.Zero;
            for (int i = 0; i < 200; i++) // the limit only guards against an endless loop
            {
                worker = ShellNative.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null);
                if (worker == IntPtr.Zero)
                {
                    break;
                }

                defView = ShellNative.FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero)
                {
                    break;
                }
            }
        }

        return defView == IntPtr.Zero
            ? IntPtr.Zero
            : ShellNative.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    // ------------------------------------------------------------------ taskbar

    public bool IsTaskbarAutoHide()
    {
        try
        {
            ShellNative.APPBARDATA data = NewAppBarData();
            if (data.hWnd == IntPtr.Zero)
            {
                return false;
            }

            ulong state = ShellNative.SHAppBarMessage(ShellNative.ABM_GETSTATE, ref data).ToUInt64();
            return (state & ShellNative.ABS_AUTOHIDE) != 0;
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the taskbar setting.", ex);
            return false;
        }
    }

    public bool SetTaskbarAutoHide(bool autoHide)
    {
        try
        {
            ShellNative.APPBARDATA data = NewAppBarData();
            if (data.hWnd == IntPtr.Zero)
            {
                Log.Warn("The taskbar was not found.");
                return false;
            }

            data.lParam = new IntPtr(autoHide ? ShellNative.ABS_AUTOHIDE : ShellNative.ABS_ALWAYSONTOP);
            ShellNative.SHAppBarMessage(ShellNative.ABM_SETSTATE, ref data);

            return IsTaskbarAutoHide() == autoHide;
        }
        catch (Exception ex)
        {
            Log.Error("Could not change the taskbar setting.", ex);
            return false;
        }
    }

    private static ShellNative.APPBARDATA NewAppBarData() => new ShellNative.APPBARDATA
    {
        cbSize = (uint)Marshal.SizeOf<ShellNative.APPBARDATA>(),
        hWnd = ShellNative.FindWindow("Shell_TrayWnd", null)
    };

    // ------------------------------------------------------------------ clean-up

    public void Dispose()
    {
        // Without the app there is no button to bring the icons back, so do not leave them hidden.
        if (_iconsHiddenByUs)
        {
            SetDesktopIconsVisible(true);
        }
    }
}
