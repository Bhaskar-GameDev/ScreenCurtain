using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Services.Capture;
using ScreenCurtain.ViewModels;
using ScreenCurtain.Views;

namespace ScreenCurtain.Services;

/// <summary>
/// Mode 1 ("Full Curtain"): owns one hidden curtain window per covered monitor and shows them
/// exactly while the curtain is on in Mode 1. The windows exist from start-up, so dropping
/// the curtain is only a "show" call.
/// </summary>
public sealed class CurtainService : IStartable, IDisposable
{
    private readonly AppServices _services;
    private readonly List<CurtainWindow> _windows = new();

    private DispatcherTimer? _keepOnTopTimer;
    private Dispatcher? _dispatcher;
    private bool _isOn;
    private bool _started;
    private bool _disposed;
    private bool _hideWaitsForShareWindow;
    private bool _snapshotHintShown;

    public CurtainService(AppServices services)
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
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        // Runs only while the curtain is on, so the app uses no CPU when idle.
        _keepOnTopTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _keepOnTopTimer.Tick += (_, _) => ForEachWindow(w => w.KeepOnTop());

        try
        {
            // Creating the shared cover model now also decodes the cover image ahead of time.
            CoverViewModel.Get(_services);
        }
        catch (Exception ex)
        {
            Log.Error("The cover settings could not be prepared.", ex);
        }

        _services.Engine.StateChanged += OnStateChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Monitors.MonitorsChanged += OnMonitorsChanged;

        Rebuild();
        Sync();
    }

    // ------------------------------------------------------------------ reacting to changes

    private void OnStateChanged(object? sender, EventArgs e) => Sync();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        try
        {
            if (e.Affects(SettingsSection.Monitors))
            {
                Rebuild();
            }

            if (e.Affects(SettingsSection.Mode) || e.Affects(SettingsSection.Monitors))
            {
                Sync();
            }

            if (e.Affects(SettingsSection.Cover))
            {
                CheckSnapshotAvailable();
            }
        }
        catch (Exception ex)
        {
            Log.Error("The curtain could not follow a settings change.", ex);
        }
    }

    private void OnMonitorsChanged(object? sender, EventArgs e)
    {
        Rebuild();
        Sync();
    }

    /// <summary>Shows or hides the curtain so that it matches the engine: on exactly in Mode 1 with the curtain on.</summary>
    private void Sync()
    {
        try
        {
            bool curtainOn = _services.Engine.IsCurtainOn;
            bool want = curtainOn && _services.Engine.Mode == CurtainMode.FullCurtain;
            if (want && !_isOn)
            {
                Show();
            }
            else if (!want && _isOn)
            {
                // Mode 2 took over while the curtain is on. The Share Window has not opened yet
                // at this moment (it reacts to the same change right after us), so lifting now
                // would leave an instant with nothing covered. Wait for it: never reveal early.
                // If it does not appear (it could not be opened), the second pass lifts anyway.
                if (curtainOn && !_disposed && !_hideWaitsForShareWindow && !IsShareWindowOpen() && _dispatcher is not null)
                {
                    _hideWaitsForShareWindow = true;
                    _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        _hideWaitsForShareWindow = false;
                        Sync();
                    }));
                    return;
                }

                _hideWaitsForShareWindow = false;
                Hide();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Showing or hiding the curtain failed.", ex);
        }
    }

    /// <summary>True when the Mode 2 Share Window is on screen and covering the mirrored picture.</summary>
    private bool IsShareWindowOpen()
    {
        try
        {
            return _services.ShareWindow is not null && _services.ShareWindow.IsOpen;
        }
        catch (Exception ex)
        {
            Log.Error("Could not ask whether the Share Window is open.", ex);
            return false;
        }
    }

    // ------------------------------------------------------------------ windows

    /// <summary>
    /// (Re)creates the curtain windows for the chosen monitors. Safe to call at any time: if the
    /// curtain is on, the new windows are shown before the old ones are removed, so nothing is revealed.
    /// </summary>
    private void Rebuild()
    {
        List<CurtainWindow> oldWindows = _windows.ToList();
        _windows.Clear();

        IReadOnlyList<MonitorInfo> monitors;
        try
        {
            // An unusable saved choice means "all monitors": better too much than too little.
            monitors = _services.Monitors.GetCoveredMonitors(_services.Settings.Current.Monitors);
        }
        catch (Exception ex)
        {
            Log.Error("Could not work out which monitors to cover; covering all of them.", ex);
            monitors = _services.Monitors.GetMonitors();
        }

        foreach (MonitorInfo monitor in monitors)
        {
            try
            {
                var window = new CurtainWindow(monitor, _services);

                // Keep the screenshot of a monitor that is still the same (for Blur / Freeze).
                CurtainWindow? previous = oldWindows.FirstOrDefault(w => Equals(w.Monitor, monitor));
                if (previous is not null)
                {
                    window.Snapshot = previous.Snapshot;
                }

                window.Prepare(warmUp: !_isOn);
                if (_isOn)
                {
                    window.ShowCurtain();
                }
                _windows.Add(window);
            }
            catch (Exception ex)
            {
                Log.Error($"Could not create the curtain for {monitor.DisplayName}.", ex);
            }
        }

        foreach (CurtainWindow window in oldWindows)
        {
            try
            {
                window.CloseForGood();
            }
            catch (Exception ex)
            {
                Log.Error("Could not close an old curtain window.", ex);
            }
        }

        if (_isOn)
        {
            PublishToPreview();
        }
    }

    private void Show()
    {
        _isOn = true;

        // Blur and Freeze need a picture of the screen. It must be taken BEFORE the curtain
        // appears, otherwise the curtain would photograph itself. Solid and Image skip this
        // step, which keeps them as fast as possible.
        bool needsSnapshot = _services.Settings.Current.Cover.Type is CoverType.Blur or CoverType.Freeze;
        foreach (CurtainWindow window in _windows)
        {
            BitmapSource? snapshot = null;
            if (needsSnapshot)
            {
                try
                {
                    snapshot = _services.Capture.CaptureSnapshot(window.Monitor);
                }
                catch (Exception ex)
                {
                    Log.Error($"No screenshot of {window.Monitor.DisplayName}; the solid color is used.", ex);
                }
            }

            try
            {
                window.Snapshot = snapshot;
            }
            catch (Exception ex)
            {
                Log.Error("Could not hand the screenshot to the curtain.", ex);
            }
        }

        ForEachWindow(w => w.ShowCurtain());
        _keepOnTopTimer?.Start();
        PublishToPreview();
    }

    private void Hide()
    {
        _isOn = false;
        _keepOnTopTimer?.Stop();
        ForEachWindow(w => w.HideCurtain());

        // The screenshots are only valid for this one drop; free the memory.
        ForEachWindow(w => w.Snapshot = null);
        PublishToPreview();
    }

    /// <summary>Tells the dashboard preview what the first curtain shows.</summary>
    private void PublishToPreview()
    {
        try
        {
            ViewerFeed feed = ViewerFeed.Get(_services);
            CurtainWindow? first = _isOn ? _windows.FirstOrDefault() : null;
            feed.SetCurtain(first?.Monitor, first?.Snapshot);
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the preview.", ex);
        }
    }

    /// <summary>
    /// When the cover is switched to Blur or Freeze while the curtain is already down, there is
    /// no picture of the screen to use (the curtain is in the way). The solid color is shown and
    /// the user is told once how to get the effect.
    /// </summary>
    private void CheckSnapshotAvailable()
    {
        if (!_isOn || _snapshotHintShown)
        {
            return;
        }

        if (_services.Settings.Current.Cover.Type is not (CoverType.Blur or CoverType.Freeze))
        {
            return;
        }

        if (_windows.Count == 0 || _windows.All(w => w.Snapshot is not null))
        {
            return;
        }

        _snapshotHintShown = true;
        try
        {
            _services.Notifier.Notify("ScreenCurtain",
                "Blur and Freeze use a picture of the screen taken just before the curtain drops. " +
                "The curtain was already down, so the solid color is shown. Lift and drop the curtain once to use them.");
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the Blur / Freeze hint.", ex);
        }
    }

    private void ForEachWindow(Action<CurtainWindow> action)
    {
        foreach (CurtainWindow window in _windows.ToList())
        {
            try
            {
                action(window);
            }
            catch (Exception ex)
            {
                Log.Error("A curtain window operation failed.", ex);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;

        try
        {
            _services.Engine.StateChanged -= OnStateChanged;
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Monitors.MonitorsChanged -= OnMonitorsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the curtain service.", ex);
        }

        _keepOnTopTimer?.Stop();
        ForEachWindow(w => w.CloseForGood());
        _windows.Clear();
    }
}
