using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using ScreenCurtain.Models;
using ScreenCurtain.Services.Capture;
using ScreenCurtain.ViewModels;
using ScreenCurtain.Views;

namespace ScreenCurtain.Services;

/// <summary>
/// Mode 2 ("Viewer-Only Curtain"): keeps the Share Window open exactly while Mode 2 is selected,
/// feeds it the live picture of the chosen monitor, and covers that picture (not the real
/// screen) when the curtain is on. Also draws the region masks into the picture while armed.
/// </summary>
public sealed class ShareWindowService : IShareWindowPresenter, IStartable, IDisposable
{
    private readonly AppServices _services;

    private ShareWindow? _window;
    private bool _started;
    private bool _minimizeHintShown;
    private bool _openHintShown;
    private bool _noMonitorHintShown;
    private (int X, int Y)? _lastPosition;
    private string? _lastMaskImageWarning;

    public ShareWindowService(AppServices services)
    {
        _services = services;
    }

    public bool IsOpen => _window is not null;

    public event EventHandler? IsOpenChanged;

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _services.Engine.StateChanged += OnStateChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Monitors.MonitorsChanged += OnMonitorsChanged;
        _services.Capture.MirrorSourceChanged += OnMirrorSourceChanged;

        Sync();
    }

    public void BringToFront()
    {
        try
        {
            _window?.BringForward();
        }
        catch (Exception ex)
        {
            Log.Error("Could not bring the Share Window to the front.", ex);
        }
    }

    // ------------------------------------------------------------------ reacting to changes

    /// <summary>
    /// Curtain, mode or armed switch changed. Everything is applied right here, before this
    /// method returns, so viewers never get a picture of the real screen after the curtain dropped.
    /// </summary>
    private void OnStateChanged(object? sender, EventArgs e) => Sync();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        try
        {
            if (e.Affects(SettingsSection.Mode))
            {
                Sync();
                if (e.Section != SettingsSection.All)
                {
                    return; // Sync applied everything already
                }
            }

            ShareWindow? window = _window;
            if (window is null)
            {
                return;
            }

            if (e.Affects(SettingsSection.Monitors))
            {
                EnsureMirror();
                ApplyPictureSize(); // another monitor may mean another size ("same as the monitor")
                ApplyMasks();
            }

            if (e.Affects(SettingsSection.Cover))
            {
                ApplyCover();
            }

            if (e.Affects(SettingsSection.Masks) || e.Affects(SettingsSection.Armed))
            {
                ApplyMasks();
            }

            if (e.Affects(SettingsSection.ShareWindow) && !ReferenceEquals(e.Source, this))
            {
                ShareWindowSettings options = _services.Settings.Current.ShareWindow;
                ApplyPictureSize();
                window.SetKeepBehind(options.KeepBehindOtherWindows);
            }
        }
        catch (Exception ex)
        {
            Log.Error("The Share Window could not follow a settings change.", ex);
        }
    }

    private void OnMonitorsChanged(object? sender, EventArgs e)
    {
        if (_window is null)
        {
            return;
        }

        EnsureMirror();
        ApplyPictureSize(); // a new resolution changes the size when it follows the monitor
        ApplyMasks();
    }

    private void OnMirrorSourceChanged(object? sender, EventArgs e)
    {
        try
        {
            ShareWindow? window = _window;
            if (window is null)
            {
                return;
            }

            window.SetMonitor(_services.Capture.MirroredMonitor);
            window.SetLiveSource(_services.Capture.MirrorSource);
            ApplyPictureSize();
        }
        catch (Exception ex)
        {
            Log.Error("Could not hand the new mirror picture to the Share Window.", ex);
        }
    }

    /// <summary>Opens or closes the Share Window to match the mode, then applies cover and masks.</summary>
    private void Sync()
    {
        try
        {
            bool want = _services.Engine.Mode == CurtainMode.ViewerOnly;

            if (want && _window is null)
            {
                Open();
            }
            else if (!want && _window is not null)
            {
                Close();
            }
            else if (_window is not null)
            {
                ApplyCover(); // first: this is the part that must never be late
                EnsureMirror();
                ApplyMasks();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Opening, closing or updating the Share Window failed.", ex);
        }
    }

    // ------------------------------------------------------------------ open / close

    private void Open()
    {
        ShareWindow? window = null;
        try
        {
            AppSettings settings = _services.Settings.Current;
            ShareWindowSettings options = settings.ShareWindow;

            window = new ShareWindow(_services.Engine.IsCurtainOn);
            window.CloseRequested += OnCloseRequested;
            window.MinimizedByUser += OnMinimizedByUser;
            window.ClientSizeChosen += OnClientSizeChosen;
            _window = window;

            EnsureMirror();
            window.SetMonitor(_services.Capture.MirroredMonitor);
            window.SetLiveSource(_services.Capture.MirrorSource);

            // Cover and masks are in place before the window becomes visible.
            ApplyCover();
            ApplyMasks();

            (int pictureWidth, int pictureHeight) = GetPictureSize();
            (int x, int y) = ChoosePosition(pictureWidth, pictureHeight);
            window.Open(x, y, pictureWidth, pictureHeight, options.KeepBehindOtherWindows);

            ViewerFeed.Get(_services).ShareWindowContent = window.ContentVisual;
            Log.Info("Share Window opened.");

            if (!_openHintShown)
            {
                _openHintShown = true;
                Notify("Mode 2 is on. In Discord or Google Meet, share the window named " +
                       "\"ScreenCurtain Share Window\" (not your whole screen).", false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("The Share Window could not be opened.", ex);
            if (window is not null)
            {
                _window = window; // so that Close() below cleans it up
                Close();
            }
            Notify("The Share Window could not be opened. Details are in app.log in the ScreenCurtain settings folder.", true);
            return;
        }

        RaiseIsOpenChanged();
    }

    private void Close()
    {
        ShareWindow? window = _window;
        _window = null;

        try
        {
            ViewerFeed.Get(_services).ShareWindowContent = null;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the preview from the Share Window.", ex);
        }

        if (window is not null)
        {
            try
            {
                _lastPosition = window.GetPosition() ?? _lastPosition;
                window.CloseRequested -= OnCloseRequested;
                window.MinimizedByUser -= OnMinimizedByUser;
                window.ClientSizeChosen -= OnClientSizeChosen;
                window.CloseForGood();
            }
            catch (Exception ex)
            {
                Log.Error("Closing the Share Window failed.", ex);
            }
        }

        try
        {
            _services.Capture.StopMirror();
            _services.Capture.FreezeFrames = false;
        }
        catch (Exception ex)
        {
            Log.Error("Stopping the screen mirror failed.", ex);
        }

        Log.Info("Share Window closed.");
        RaiseIsOpenChanged();
    }

    /// <summary>
    /// Where the window opens: where it was last time, otherwise centered on a monitor that is
    /// NOT the mirrored one (if there is a second monitor), so it does not sit in its own picture.
    /// </summary>
    private (int X, int Y) ChoosePosition(int pictureWidth, int pictureHeight)
    {
        try
        {
            IReadOnlyList<MonitorInfo> monitors = _services.Monitors.GetMonitors();

            if (_lastPosition is (int lastX, int lastY) &&
                monitors.Any(m => lastX >= m.X - 100 && lastX < m.X + m.Width - 100 && lastY >= m.Y - 20 && lastY < m.Y + m.Height - 100))
            {
                return (lastX, lastY);
            }

            MonitorInfo? mirrored = _services.Capture.MirroredMonitor;
            MonitorInfo? host = monitors.FirstOrDefault(m => mirrored is null ||
                                    !string.Equals(m.DeviceName, mirrored.DeviceName, StringComparison.OrdinalIgnoreCase))
                                ?? mirrored
                                ?? monitors.FirstOrDefault();
            if (host is null)
            {
                return (100, 100);
            }

            int x = host.X + Math.Max(0, (host.Width - pictureWidth) / 2);
            int y = host.Y + Math.Max(0, (host.Height - pictureHeight - 40) / 2);
            return (x, y);
        }
        catch (Exception ex)
        {
            Log.Error("Could not choose a place for the Share Window.", ex);
            return (100, 100);
        }
    }

    // ------------------------------------------------------------------ the size of the picture

    /// <summary>
    /// How large the picture viewers receive is, in real pixels. Normally the width and height
    /// from the settings; with "MatchMonitorSize" the mirrored monitor's own resolution instead,
    /// so viewers see the screen pixel for pixel.
    /// </summary>
    private (int Width, int Height) GetPictureSize()
    {
        int width = 1280;
        int height = 720;

        try
        {
            ShareWindowSettings options = _services.Settings.Current.ShareWindow;
            width = options.Width;
            height = options.Height;

            if (options.MatchMonitorSize)
            {
                MonitorInfo? monitor = _services.Capture.MirroredMonitor ?? FindMirrorMonitor();
                if (monitor is not null && monitor.Width > 0 && monitor.Height > 0)
                {
                    width = monitor.Width;
                    height = monitor.Height;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not work out the size of the Share Window picture; the saved size is used.", ex);
        }

        // The same limits the settings file uses, so a strange value can never break the window.
        return (Math.Clamp(width, 320, 7680), Math.Clamp(height, 180, 4320));
    }

    private MonitorInfo? FindMirrorMonitor()
    {
        try
        {
            return _services.Monitors.GetMirrorMonitor(_services.Settings.Current.Monitors);
        }
        catch (Exception ex)
        {
            Log.Error("Could not find the monitor to mirror.", ex);
            return null;
        }
    }

    /// <summary>Gives the open window the size it should have right now.</summary>
    private void ApplyPictureSize()
    {
        ShareWindow? window = _window;
        if (window is null)
        {
            return;
        }

        try
        {
            (int width, int height) = GetPictureSize();
            window.SetClientSize(width, height);
        }
        catch (Exception ex)
        {
            Log.Error("Could not resize the Share Window.", ex);
        }
    }

    // ------------------------------------------------------------------ what the window shows

    /// <summary>Starts (or retargets) the live picture for the monitor chosen on the Monitors page.</summary>
    private void EnsureMirror()
    {
        ShareWindow? window = _window;
        if (window is null)
        {
            return;
        }

        try
        {
            MonitorInfo? monitor = _services.Monitors.GetMirrorMonitor(_services.Settings.Current.Monitors);
            if (monitor is null)
            {
                _services.Capture.StopMirror();
                window.SetMonitor(null);
                window.SetLiveSource(null);

                if (!_noMonitorHintShown)
                {
                    _noMonitorHintShown = true;
                    Notify("No monitor was found to mirror, so the Share Window is black for now.", true);
                }
                return;
            }

            _services.Capture.StartMirror(monitor); // does nothing if this monitor is mirrored already
            window.SetMonitor(_services.Capture.MirroredMonitor ?? monitor);
            window.SetLiveSource(_services.Capture.MirrorSource);
        }
        catch (Exception ex)
        {
            Log.Error("Could not start mirroring for the Share Window.", ex);
        }
    }

    /// <summary>Covers or uncovers the picture according to the curtain state and the cover type.</summary>
    private void ApplyCover()
    {
        ShareWindow? window = _window;
        if (window is null)
        {
            return;
        }

        bool curtainOn = true; // if the state cannot even be read, stay covered
        try
        {
            curtainOn = _services.Engine.IsCurtainOn;
            CoverSettings cover = _services.Settings.Current.Cover;

            bool frozen = window.ApplyCover(curtainOn, cover.Type, CoverViewModel.BlurRadiusFromStrength(cover.BlurStrength));

            // While the frozen picture is shown the capture pauses: nothing new may reach viewers.
            _services.Capture.FreezeFrames = frozen;
        }
        catch (Exception ex)
        {
            Log.Error("Applying the cover to the Share Window failed.", ex);
            if (curtainOn)
            {
                // Never reveal because of an error: better a black window than the real screen.
                window.BlackOut();
            }
        }
    }

    /// <summary>Draws the enabled masks of the mirrored monitor into the picture (only while armed).</summary>
    private void ApplyMasks()
    {
        ShareWindow? window = _window;
        if (window is null)
        {
            return;
        }

        try
        {
            window.ClearMasks();

            AppSettings settings = _services.Settings.Current;
            MonitorInfo? mirrored = _services.Capture.MirroredMonitor;

            if (mirrored is not null && _services.Engine.IsArmed && settings.Masks.Enabled)
            {
                foreach (MaskRegion mask in settings.Masks.Regions)
                {
                    if (mask is null || !mask.Enabled || !BelongsTo(mask, mirrored))
                    {
                        continue;
                    }

                    ImageSource? picture = null;
                    if (mask.Style == MaskStyle.Image)
                    {
                        picture = ImageLoader.TryLoadCached(mask.ImagePath, Math.Max(mirrored.Width, 640), out string? error);
                        if (picture is null && !string.IsNullOrWhiteSpace(mask.ImagePath) &&
                            !string.Equals(_lastMaskImageWarning, mask.ImagePath, StringComparison.OrdinalIgnoreCase))
                        {
                            _lastMaskImageWarning = mask.ImagePath;
                            Log.Warn($"Mask image unusable ({error}); the mask is black instead.");
                            Notify($"A mask image could not be opened, so that mask is black instead: {mask.ImagePath}", true);
                        }
                    }

                    window.AddMask(mask.X, mask.Y, mask.Width, mask.Height, mask.Style, picture);
                }
            }

            window.LayoutMasks();
        }
        catch (Exception ex)
        {
            Log.Error("Applying the masks to the Share Window failed.", ex);
        }
    }

    /// <summary>A mask without a monitor name belongs to the main monitor.</summary>
    private static bool BelongsTo(MaskRegion mask, MonitorInfo monitor)
    {
        return string.IsNullOrWhiteSpace(mask.Monitor)
            ? monitor.IsPrimary
            : string.Equals(mask.Monitor, monitor.DeviceName, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ things the user did with the window

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        try
        {
            // Closing the Share Window means leaving Mode 2. If the curtain is on, Mode 1 takes
            // over and covers the real screen, so nothing is revealed.
            _services.Engine.SetMode(CurtainMode.FullCurtain, "Share Window closed");
        }
        catch (Exception ex)
        {
            Log.Error("Leaving Mode 2 after the Share Window was closed failed.", ex);
        }
    }

    private void OnMinimizedByUser(object? sender, EventArgs e)
    {
        if (_minimizeHintShown)
        {
            return;
        }

        _minimizeHintShown = true;
        Notify("The Share Window was restored: while it is minimized, viewers only get a frozen picture. " +
               "It can stay behind your other windows instead.", false);
    }

    private void OnClientSizeChosen(int width, int height)
    {
        try
        {
            ShareWindowSettings options = _services.Settings.Current.ShareWindow;
            int clampedWidth = Math.Clamp(width, 320, 7680);
            int clampedHeight = Math.Clamp(height, 180, 4320);
            if (options.Width == clampedWidth && options.Height == clampedHeight && !options.MatchMonitorSize)
            {
                return;
            }

            // Dragging the border is choosing a size by hand, so "same as the mirrored monitor"
            // is switched off; otherwise the window would jump back to the monitor's size.
            options.MatchMonitorSize = false;

            // Remember the size the user dragged, like any other setting.
            options.Width = clampedWidth;
            options.Height = clampedHeight;
            _services.Settings.NotifyChanged(SettingsSection.ShareWindow, this);
        }
        catch (Exception ex)
        {
            Log.Error("Could not remember the new Share Window size.", ex);
        }
    }

    // ------------------------------------------------------------------ helpers

    private void Notify(string text, bool isWarning)
    {
        try
        {
            _services.Notifier?.Notify("ScreenCurtain", text, isWarning);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show a Share Window message.", ex);
        }
    }

    private void RaiseIsOpenChanged()
    {
        EventHandler? handlers = IsOpenChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Error("A Share Window listener failed.", ex);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _services.Engine.StateChanged -= OnStateChanged;
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Monitors.MonitorsChanged -= OnMonitorsChanged;
            _services.Capture.MirrorSourceChanged -= OnMirrorSourceChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the Share Window service.", ex);
        }

        if (_window is not null)
        {
            Close();
        }
    }
}
