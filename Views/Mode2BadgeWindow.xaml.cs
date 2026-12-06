using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.Views;

/// <summary>
/// The small "Curtain ON (Mode 2)" notice at the top of the real screen. It never takes the
/// keyboard focus, mouse clicks go straight through it, and it is hidden from screen capture:
/// only the person at the PC sees it.
/// </summary>
public partial class Mode2BadgeWindow : Window
{
    private const int TopMargin = 14;

    private IntPtr _hwnd;
    private bool _allowClose;
    private MonitorInfo? _monitor;

    public Mode2BadgeWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Center();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            _hwnd = new WindowInteropHelper(this).Handle;

            // TRANSPARENT: mouse clicks pass through.  NOACTIVATE: never takes focus.  TOOLWINDOW: not in Alt+Tab.
            long style = NativeMethods.GetWindowStyleEx(_hwnd);
            NativeMethods.SetWindowStyleEx(_hwnd,
                style | CaptureNative.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW);

            // Left out of every screen capture. If Windows refuses, the notice is merely visible to
            // viewers too (it contains nothing private), so this is logged and otherwise ignored.
            if (!NativeMethods.SetWindowDisplayAffinity(_hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE))
            {
                Log.Warn($"The Mode 2 notice could not be hidden from screen capture (Windows error {Marshal.GetLastWin32Error()}).");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Preparing the Mode 2 notice failed (not serious).", ex);
        }
    }

    /// <summary>The two lines under the title. An empty line is left out.</summary>
    public void SetText(string detail, string warning)
    {
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        WarningText.Text = warning;
        WarningText.Visibility = string.IsNullOrWhiteSpace(warning) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Shows the notice at the top center of <paramref name="monitor"/> (or moves it there).</summary>
    public void ShowOn(MonitorInfo monitor)
    {
        _monitor = monitor;

        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!IsVisible)
        {
            // Onto the right monitor first, so the window gets that monitor's scaling before it is drawn.
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
                monitor.X + (monitor.Width / 4), monitor.Y + TopMargin, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            Show();
            UpdateLayout();
        }

        Center();
    }

    public void HideBadge()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    /// <summary>Called now and then while visible: back above the other always-on-top windows.</summary>
    public void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible)
        {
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
    /// Centers the window at the top of its monitor, in real pixels. Its size follows its text
    /// (and the monitor's scaling), so the size is read back from Windows rather than calculated.
    /// </summary>
    private void Center()
    {
        try
        {
            MonitorInfo? monitor = _monitor;
            if (monitor is null || _hwnd == IntPtr.Zero || !IsVisible)
            {
                return;
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT rect))
                {
                    return;
                }

                int width = rect.Right - rect.Left;
                int x = monitor.X + Math.Max(0, (monitor.Width - width) / 2);
                int y = monitor.Y + TopMargin;
                if (rect.Left == x && rect.Top == y)
                {
                    return;
                }

                NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, x, y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Placing the Mode 2 notice failed (not serious).", ex);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Only ever closed by the app itself (and always at exit).
        if (!_allowClose && !App.IsExiting)
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }
}
