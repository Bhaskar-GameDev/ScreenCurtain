using System;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Views;

namespace ScreenCurtain.Services;

/// <summary>
/// Mode 2 leaves the real screen untouched, so the user has no sign that the curtain is on, and
/// nothing tells them that it only covers the Share Window. Someone who shares the ENTIRE SCREEN
/// in Mode 2 drops the curtain and keeps showing everything without noticing.
/// This service shows a small notice on the real screen while the curtain is on in Mode 2. It
/// says what is covered and which key covers the real screen instead. The notice is hidden from
/// screen capture and shrinks to one line after a few seconds.
/// </summary>
public sealed class Mode2BadgeService : IStartable, IDisposable
{
    private static readonly TimeSpan FullTextTime = TimeSpan.FromSeconds(12);

    private readonly AppServices _services;

    private Mode2BadgeWindow? _window;
    private DispatcherTimer? _keepOnTopTimer;
    private DispatcherTimer? _shrinkTimer;
    private bool _started;
    private bool _disposed;
    private bool _showing;

    public Mode2BadgeService(AppServices services)
    {
        _services = services;
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;

        // Only runs while the notice is visible.
        _keepOnTopTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _keepOnTopTimer.Tick += (_, _) => KeepOnTop();

        _shrinkTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = FullTextTime
        };
        _shrinkTimer.Tick += (_, _) => Shrink();

        _services.Engine.StateChanged += OnStateChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Monitors.MonitorsChanged += OnMonitorsChanged;

        Sync();
    }

    private void OnStateChanged(object? sender, EventArgs e) => Sync();

    private void OnMonitorsChanged(object? sender, EventArgs e) => Sync();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.Mode) || e.Affects(SettingsSection.ShareWindow) ||
            e.Affects(SettingsSection.Monitors) || e.Affects(SettingsSection.Hotkeys))
        {
            Sync();
        }
    }

    /// <summary>Shows the notice exactly while the curtain is on in Mode 2 (and the option is switched on).</summary>
    private void Sync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            AppSettings settings = _services.Settings.Current;
            bool want = _services.Engine.IsCurtainOn
                        && _services.Engine.Mode == CurtainMode.ViewerOnly
                        && settings.ShareWindow.ShowCurtainNotice;

            MonitorInfo? monitor = want ? FindMonitor(settings) : null;
            if (!want || monitor is null)
            {
                Hide();
                return;
            }

            _window ??= new Mode2BadgeWindow();

            if (!_showing)
            {
                // A fresh drop of the curtain: the full explanation first.
                _window.SetText(
                    "Only people watching the \"ScreenCurtain Share Window\" see the cover.",
                    EntireScreenWarning(settings));
                _shrinkTimer?.Stop();
                _shrinkTimer?.Start();
            }

            _showing = true;
            _window.ShowOn(monitor);
            _keepOnTopTimer?.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Showing the Mode 2 notice failed (not serious).", ex);
        }
    }

    private static string EntireScreenWarning(AppSettings settings)
    {
        string keys = settings.Hotkeys.SwitchMode;
        string how = string.IsNullOrWhiteSpace(keys)
            ? "switch to Mode 1 (tray icon or dashboard)"
            : $"press {keys} (Mode 1)";
        return $"Sharing your ENTIRE SCREEN? Then viewers still see everything: {how} to cover your real screen.";
    }

    /// <summary>The monitor that is mirrored (that is the one the user is working on for the viewers).</summary>
    private MonitorInfo? FindMonitor(AppSettings settings)
    {
        try
        {
            return _services.Capture.MirroredMonitor
                   ?? _services.Monitors.GetMirrorMonitor(settings.Monitors);
        }
        catch (Exception ex)
        {
            Log.Error("Could not find the monitor for the Mode 2 notice.", ex);
            return _services.Monitors.GetPrimary();
        }
    }

    /// <summary>After a few seconds only the title line stays, so the notice is not in the way.</summary>
    private void Shrink()
    {
        try
        {
            _shrinkTimer?.Stop();
            if (_showing)
            {
                _window?.SetText("", "");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Shrinking the Mode 2 notice failed (not serious).", ex);
        }
    }

    private void KeepOnTop()
    {
        try
        {
            _window?.KeepOnTop();
        }
        catch (Exception ex)
        {
            Log.Error("Keeping the Mode 2 notice on top failed (not serious).", ex);
        }
    }

    private void Hide()
    {
        _showing = false;
        _keepOnTopTimer?.Stop();
        _shrinkTimer?.Stop();

        try
        {
            _window?.HideBadge();
        }
        catch (Exception ex)
        {
            Log.Error("Hiding the Mode 2 notice failed (not serious).", ex);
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
            _services.Engine.StateChanged -= OnStateChanged;
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Monitors.MonitorsChanged -= OnMonitorsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the Mode 2 notice service.", ex);
        }

        _keepOnTopTimer?.Stop();
        _shrinkTimer?.Stop();

        try
        {
            _window?.CloseForGood();
        }
        catch (Exception ex)
        {
            Log.Error("Could not close the Mode 2 notice.", ex);
        }

        _window = null;
    }
}
