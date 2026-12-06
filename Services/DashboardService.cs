using System;
using System.Collections.Generic;
using System.Windows;
using ScreenCurtain.Interop;
using ScreenCurtain.ViewModels;
using ScreenCurtain.Views;

namespace ScreenCurtain.Services;

/// <summary>
/// Owns the dashboard window: creates it the first time it is needed, shows it, brings it to
/// the front, and closes it for real when the app exits.
/// </summary>
public sealed class DashboardService : IDashboardHost, IStartable, IDisposable
{
    private readonly AppServices _services;
    private readonly IReadOnlyList<PageViewModel> _pages;

    private DashboardViewModel? _viewModel;
    private DashboardWindow? _window;
    private bool _disposed;

    public DashboardService(AppServices services, IReadOnlyList<PageViewModel> pages)
    {
        _services = services;
        _pages = pages;
    }

    /// <summary>True while the user can see the dashboard (open and not minimized).</summary>
    public bool IsVisible
    {
        get
        {
            try
            {
                return _window is not null && _window.IsOnScreen;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public void Start()
    {
        // "Start minimized" = stay in the tray until the user opens the dashboard.
        if (!_services.Settings.Current.General.StartMinimized)
        {
            Show();
        }
    }

    public void Show()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            DashboardWindow window = EnsureWindow();

            if (!window.IsVisible)
            {
                window.Show();
            }

            if (window.WindowState == WindowState.Minimized)
            {
                // Restore through Windows first: that brings back a maximized window as maximized.
                if (!UiNative.RestoreIfMinimized(window.Handle))
                {
                    window.WindowState = WindowState.Normal;
                }
            }

            window.Activate();
            UiNative.BringToFront(window.Handle);
        }
        catch (Exception ex)
        {
            Log.Error("The dashboard could not be opened.", ex);
            DiscardBrokenWindow();
            TryNotify("ScreenCurtain",
                "The dashboard could not be opened. Hotkeys and the tray menu still work. Details are in app.log.");
        }
    }

    /// <summary>Creates the window and its view model on first use (they need every service to be running).</summary>
    private DashboardWindow EnsureWindow()
    {
        if (_window is not null)
        {
            return _window;
        }

        _viewModel ??= new DashboardViewModel(_services, _pages);
        _window = new DashboardWindow(_viewModel);
        return _window;
    }

    /// <summary>After a failure, throw the half-made window away so the next "Open dashboard" starts clean.</summary>
    private void DiscardBrokenWindow()
    {
        DashboardWindow? broken = _window;
        _window = null;

        if (broken is null)
        {
            return;
        }

        try
        {
            broken.AllowClose = true;
            broken.Close();
        }
        catch (Exception ex)
        {
            Log.Error("Could not close the broken dashboard window.", ex);
        }
    }

    private void TryNotify(string title, string text)
    {
        try
        {
            _services.Notifier?.Notify(title, text, isWarning: true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show a message about the dashboard.", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (_window is not null)
            {
                _window.AllowClose = true; // this time closing must really close
                _window.Close();           // also tells the open page to stop (see DashboardWindow.OnClosed)
                _window = null;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not close the dashboard window.", ex);
        }

        try
        {
            _viewModel?.Dispose();
            _viewModel = null;
        }
        catch (Exception ex)
        {
            Log.Error("Could not shut down the dashboard view model.", ex);
        }
    }
}
