using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using ScreenCurtain.Interop;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels;

namespace ScreenCurtain.Views;

/// <summary>
/// The dashboard (main window). Closing it only hides it: the app keeps running in the
/// system tray until "Exit" is chosen there.
/// </summary>
public partial class DashboardWindow : Window
{
    private readonly DashboardViewModel _viewModel;
    private IntPtr _hwnd;
    private bool _pageShown = true; // the XAML starts with the page bound into PageHost

    public DashboardWindow(DashboardViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        DataContext = viewModel;

        IsVisibleChanged += OnIsVisibleChanged;
        StateChanged += OnWindowStateChanged;
        ThemeService.ThemeChanged += OnThemeChanged;

        // Until the window is really on screen, no page needs to exist.
        UpdatePageHost();
    }

    /// <summary>Set to true by the app when it exits; only then does closing really close the window.</summary>
    public bool AllowClose { get; set; }

    /// <summary>True while the user can actually see the dashboard (not hidden, not minimized).</summary>
    public bool IsOnScreen => IsVisible && WindowState != WindowState.Minimized;

    /// <summary>The Windows handle of this window (zero before it was shown the first time).</summary>
    public IntPtr Handle => _hwnd;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            UiNative.TrySetDarkTitleBar(_hwnd, ThemeService.IsDark);
        }
        catch (Exception ex)
        {
            Log.Error("Could not set the title bar color (not serious).", ex);
        }
    }

    // ------------------------------------------------------------------ close = hide

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && !App.IsExiting)
        {
            // The X button only sends the dashboard to the tray (but at exit it really closes).
            e.Cancel = true;
            try
            {
                Hide();
            }
            catch (Exception ex)
            {
                Log.Error("Could not hide the dashboard.", ex);
            }
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        IsVisibleChanged -= OnIsVisibleChanged;
        StateChanged -= OnWindowStateChanged;

        try
        {
            _viewModel.SetHostVisible(false);
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the open dashboard page.", ex);
        }

        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ only work while visible

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePageHost();

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdatePageHost();

    /// <summary>
    /// While the dashboard is hidden in the tray or minimized, the open page is taken off the
    /// window and told to stop, so its live previews and timers use no CPU. When the dashboard
    /// comes back, the page is put back and started again.
    /// </summary>
    private void UpdatePageHost()
    {
        try
        {
            bool show = IsOnScreen;
            if (show == _pageShown)
            {
                return;
            }

            _pageShown = show;

            if (show)
            {
                _viewModel.SetHostVisible(true);
                PageHost.SetBinding(ContentControl.ContentProperty, new Binding(nameof(DashboardViewModel.SelectedPage)));
            }
            else
            {
                BindingOperations.ClearBinding(PageHost, ContentControl.ContentProperty);
                PageHost.Content = null;
                _viewModel.SetHostVisible(false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the dashboard page area.", ex);
        }
    }

    // ------------------------------------------------------------------ title bar follows the theme

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        try
        {
            if (_hwnd == IntPtr.Zero)
            {
                return; // not shown yet: OnSourceInitialized will pick the right color
            }

            if (UiNative.TrySetDarkTitleBar(_hwnd, ThemeService.IsDark))
            {
                UiNative.RedrawFrame(_hwnd);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the title bar color (not serious).", ex);
        }
    }
}
