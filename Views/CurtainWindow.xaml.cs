using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.Views;

/// <summary>
/// The Mode 1 curtain: a borderless, always-on-top window that covers exactly one monitor.
/// It is created at startup and kept hidden, so dropping the curtain is only a "show" call.
/// </summary>
public partial class CurtainWindow : Window
{
    private const int OffScreen = -32000;

    private readonly AppServices _services;
    private IntPtr _hwnd;
    private bool _wantVisible;
    private bool _menuOpen;
    private bool _allowClose;

    public CurtainWindow(MonitorInfo monitor, AppServices services)
    {
        InitializeComponent();
        Monitor = monitor;
        _services = services;
    }

    /// <summary>The monitor this window covers.</summary>
    public MonitorInfo Monitor { get; }

    /// <summary>
    /// The screenshot of this monitor used by the Blur and Freeze covers (taken just before the
    /// curtain dropped), or null. Without it those covers show the solid color.
    /// </summary>
    public BitmapSource? Snapshot
    {
        get => Cover.Snapshot as BitmapSource;
        set => Cover.Snapshot = value;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;

        // TOOLWINDOW: not listed in Alt+Tab.  NOACTIVATE: never steals keyboard focus from the app in use.
        long style = NativeMethods.GetWindowStyleEx(_hwnd);
        NativeMethods.SetWindowStyleEx(_hwnd, style | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
    }

    /// <summary>
    /// Creates the real Windows window without showing it. With <paramref name="warmUp"/> the window is
    /// drawn once far off-screen, so the very first curtain drop is as fast as all later ones.
    /// </summary>
    public void Prepare(bool warmUp)
    {
        _hwnd = new WindowInteropHelper(this).EnsureHandle();

        if (!warmUp)
        {
            return;
        }

        try
        {
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
                OffScreen, OffScreen, Monitor.Width, Monitor.Height, NativeMethods.SWP_NOACTIVATE);
            Show();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(FinishWarmUp));
        }
        catch (Exception ex)
        {
            Log.Error("Curtain warm-up failed (not serious).", ex);
        }
    }

    private void FinishWarmUp()
    {
        try
        {
            // If the curtain was dropped during warm-up, it must stay visible.
            if (!_wantVisible && !_allowClose)
            {
                Hide();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Finishing the curtain warm-up failed (not serious).", ex);
        }
    }

    public void ShowCurtain()
    {
        _wantVisible = true;
        MoveOntoMonitor(); // position first, so nothing is ever shown in the wrong place
        if (!IsVisible)
        {
            Show();
        }
        MoveOntoMonitor();
    }

    public void HideCurtain()
    {
        _wantVisible = false;

        // If the right-click menu is open (curtain lifted by hotkey meanwhile), close it too.
        EmergencyMenu.IsOpen = false;
        _menuOpen = false;

        Hide();
    }

    /// <summary>Called a few times per second while the curtain is on.</summary>
    public void KeepOnTop()
    {
        if (!_wantVisible || _menuOpen || _hwnd == IntPtr.Zero)
        {
            return; // while our own right-click menu is open it must stay above the curtain
        }

        if (!CoversMonitor())
        {
            MoveOntoMonitor();
            return;
        }

        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public void CloseForGood()
    {
        _allowClose = true;
        _wantVisible = false;
        Close();
    }

    /// <summary>
    /// Places the window exactly over its monitor, in real pixels, at the top of the always-on-top group.
    /// Moving between monitors with different scaling makes Windows resize the window once,
    /// so the result is checked and the move repeated until it is exact.
    /// </summary>
    private void MoveOntoMonitor()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
                Monitor.X, Monitor.Y, Monitor.Width, Monitor.Height, NativeMethods.SWP_NOACTIVATE);

            if (CoversMonitor())
            {
                return;
            }
        }

        Log.Warn($"Curtain could not be sized exactly to {Monitor.DisplayName}.");
    }

    private bool CoversMonitor()
    {
        return NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT rect)
               && rect.Left == Monitor.X
               && rect.Top == Monitor.Y
               && rect.Right - rect.Left == Monitor.Width
               && rect.Bottom - rect.Top == Monitor.Height;
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e) => _menuOpen = true;

    private void OnMenuClosed(object sender, RoutedEventArgs e) => _menuOpen = false;

    /// <summary>The emergency way out when no hotkey works: right-click the curtain, then this menu entry.</summary>
    private void OnLiftClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            _services.Engine.SetCurtain(false, "Curtain right-click menu");
        }
        catch (Exception ex)
        {
            Log.Error("Lifting the curtain from its right-click menu failed.", ex);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // The curtain is only ever closed by the app itself (and always at exit).
        if (!_allowClose && !App.IsExiting)
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }
}
