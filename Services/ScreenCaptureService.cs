using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Services.Capture;

namespace ScreenCurtain.Services;

/// <summary>
/// Takes pictures of the screen: single screenshots (for the Blur / Freeze covers and the
/// previews) and the live "mirror" of one monitor that the Share Window shows in Mode 2.
/// The mirror uses Windows.Graphics.Capture when possible and falls back to the older GDI method
/// by itself if that is missing or fails. Nothing runs (no CPU use) while nobody is mirroring.
/// </summary>
public sealed class ScreenCaptureService : IScreenCaptureService, IStartable, IDisposable, IMirrorFrameTarget
{
    private const string WgcName = "Windows.Graphics.Capture";
    private const string GdiName = "GDI";

    private readonly AppServices _services;
    private readonly LogThrottle _frameLog = new(TimeSpan.FromSeconds(30));

    private Dispatcher? _dispatcher;
    private IMirrorBackend? _backend;
    private MonitorInfo? _monitor;
    private WriteableBitmap? _bitmap;
    private bool _freeze;
    private bool _started;
    private bool _disposed;

    // After Windows.Graphics.Capture failed twice, the GDI method is used until the app is
    // restarted: switching back and forth would only make the picture stutter.
    private const int MaxWgcFailures = 2;
    private int _wgcFailures;
    private bool? _wgcSupported;

    // How often the GDI method failed without delivering a single picture in between.
    private const int MaxGdiFailuresInARow = 3;
    private int _gdiFailuresInARow;
    private bool _wgcProblemShown;
    private bool _mirrorProblemShown;

    public ScreenCaptureService(AppServices services)
    {
        _services = services;
    }

    public ImageSource? MirrorSource => _bitmap;

    public event EventHandler? MirrorSourceChanged;

    public bool IsMirroring => _backend is not null;

    /// <summary>Set from StartMirror until StopMirror (also while a capture method is being swapped).</summary>
    public MonitorInfo? MirroredMonitor => _monitor;

    public string BackendName => _backend?.Name ?? (CanUseWgc() ? WgcName : GdiName);

    public bool FreezeFrames
    {
        get => _freeze;
        set
        {
            if (_freeze == value)
            {
                return;
            }

            // Set first: a picture that is already on its way to the screen is dropped (see WriteFrame).
            _freeze = value;

            try
            {
                _backend?.SetPaused(value);
            }
            catch (Exception ex)
            {
                Log.Error("Could not pause or resume the screen mirror.", ex);
            }
        }
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Monitors.MonitorsChanged += OnMonitorsChanged;
    }

    // ------------------------------------------------------------------ screenshots

    public BitmapSource? CaptureSnapshot(MonitorInfo monitor)
    {
        if (monitor is null)
        {
            return null;
        }

        return ScreenGrabber.Capture(monitor); // never throws; null when it failed
    }

    // ------------------------------------------------------------------ live mirror

    public void StartMirror(MonitorInfo monitor)
    {
        if (_disposed || monitor is null)
        {
            return;
        }

        try
        {
            _dispatcher ??= Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            if (_backend is not null && Equals(_monitor, monitor))
            {
                return; // already mirroring exactly this
            }

            StopBackend();
            _monitor = monitor;
            _gdiFailuresInARow = 0;

            // A picture object exists from the first moment (black until the first frame arrives),
            // so the Share Window always has something to show.
            EnsureBitmap(monitor.Width, monitor.Height);

            StartBackend(monitor, allowWgc: true);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not start mirroring {monitor.DisplayName}.", ex);
        }
    }

    public void StopMirror()
    {
        try
        {
            StopBackend();
            _monitor = null;

            if (_bitmap is not null)
            {
                _bitmap = null;
                RaiseMirrorSourceChanged();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the screen mirror cleanly.", ex);
        }
    }

    private void StartBackend(MonitorInfo monitor, bool allowWgc)
    {
        ShareWindowSettings options = _services.Settings.Current.ShareWindow;
        int fps = options.FramesPerSecond;
        bool cursor = options.ShowCursor;

        IMirrorBackend? backend = null;

        if (allowWgc && CanUseWgc())
        {
            try
            {
                backend = CreateWgcBackend(monitor, fps, cursor);
                if (backend is not null)
                {
                    backend.SetPaused(_freeze);
                    backend.Start();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Windows.Graphics.Capture could not start; using the GDI method instead.", ex);
                SafeDispose(backend);
                backend = null;
                _wgcFailures++;
            }
        }

        if (backend is null)
        {
            try
            {
                backend = new GdiCapture(monitor, this, fps, cursor);
                backend.SetPaused(_freeze);
                backend.Start();
            }
            catch (Exception ex)
            {
                Log.Error("The GDI screen copy could not start either. The Share Window stays black.", ex);
                SafeDispose(backend);
                backend = null;
                NotifyMirrorProblem();
            }
        }

        _backend = backend;
        if (backend is not null)
        {
            Log.Info($"Mirroring {monitor.DisplayName} with {backend.Name}.");
        }
    }

    private void StopBackend()
    {
        IMirrorBackend? backend = _backend;
        _backend = null; // first: pictures that are still on their way are ignored from now on
        SafeDispose(backend);
    }

    private static void SafeDispose(IMirrorBackend? backend)
    {
        try
        {
            backend?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Stopping a screen capture method failed.", ex);
        }
    }

    private bool CanUseWgc()
    {
        if (_wgcFailures >= MaxWgcFailures)
        {
            return false;
        }

        if (_wgcSupported is null)
        {
            try
            {
                _wgcSupported = IsWgcSupported();
            }
            catch (Exception ex)
            {
                // Also lands here when the Windows parts this needs are missing altogether.
                Log.Warn($"Windows.Graphics.Capture cannot be used: {ex.Message}");
                _wgcSupported = false;
            }
        }

        return _wgcSupported == true;
    }

    // The two methods below are kept separate (and not inlined) so that a PC without the
    // Windows.Graphics.Capture parts fails inside the try/catch blocks above, never outside.

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsWgcSupported()
    {
#if WGC
        return WgcCapture.IsAvailable();
#else
        return false;
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private IMirrorBackend? CreateWgcBackend(MonitorInfo monitor, int framesPerSecond, bool showCursor)
    {
#if WGC
        return new WgcCapture(monitor, this, framesPerSecond, showCursor);
#else
        return null;
#endif
    }

    // ------------------------------------------------------------------ pictures arriving from a capture method

    void IMirrorFrameTarget.SubmitFrame(IMirrorBackend source, byte[] pixels, int width, int height, Action completed)
    {
        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            completed();
            return;
        }

        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                try
                {
                    WriteFrame(source, pixels, width, height);
                }
                catch (Exception ex)
                {
                    _frameLog.Error("Showing a mirrored picture failed.", ex);
                }
                finally
                {
                    completed();
                }
            }));
        }
        catch (Exception ex)
        {
            _frameLog.Error("Could not pass a mirrored picture to the screen.", ex);
            completed();
        }
    }

    /// <summary>UI thread: copies one picture into the bitmap the Share Window shows.</summary>
    private void WriteFrame(IMirrorBackend source, byte[] pixels, int width, int height)
    {
        // Ignore leftovers from a capture method that was stopped, and everything while frozen.
        if (!ReferenceEquals(source, _backend) || _freeze || _disposed)
        {
            return;
        }

        if (width <= 0 || height <= 0 || pixels.Length < (long)width * height * 4)
        {
            return;
        }

        EnsureBitmap(width, height);
        _bitmap?.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        _gdiFailuresInARow = 0; // pictures are flowing
    }

    /// <summary>Makes sure the mirror bitmap exists in this size (a new object when the size changed).</summary>
    private void EnsureBitmap(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (_bitmap is not null && _bitmap.PixelWidth == width && _bitmap.PixelHeight == height)
        {
            return;
        }

        // Bgr32: four bytes per pixel, the fourth is ignored. GDI leaves that byte undefined,
        // so a format with real transparency would show garbage (or nothing at all).
        _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        RaiseMirrorSourceChanged();
    }

    void IMirrorFrameTarget.ReportFailure(IMirrorBackend source, string what, Exception? exception)
    {
        Log.Error($"{what} ({source.Name}).", exception);

        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        try
        {
            dispatcher.BeginInvoke(new Action(() => HandleFailure(source)));
        }
        catch (Exception ex)
        {
            Log.Error("Could not react to a capture failure.", ex);
        }
    }

    /// <summary>UI thread: replaces a capture method that stopped working, so the mirror keeps running.</summary>
    private void HandleFailure(IMirrorBackend source)
    {
        try
        {
            if (_disposed || !ReferenceEquals(source, _backend))
            {
                return; // it was replaced or stopped in the meantime
            }

            MonitorInfo? monitor = _monitor;
            bool wasWgc = source.Name == WgcName;
            StopBackend();

            if (monitor is null)
            {
                return;
            }

            if (wasWgc)
            {
                _wgcFailures++;
                Log.Warn("Switching the screen mirror to the GDI method.");
                StartBackend(monitor, allowWgc: false);

                if (!_wgcProblemShown && _backend is not null)
                {
                    _wgcProblemShown = true;
                    Notify("The fast screen mirror (Windows.Graphics.Capture) stopped working, so the " +
                           "compatibility method is used now. The Share Window keeps running.");
                }
            }
            else
            {
                // The GDI method itself failed: try again with the current monitor data, but not
                // forever (a method that fails every time would only burn CPU and fill the log).
                _gdiFailuresInARow++;
                if (_gdiFailuresInARow > MaxGdiFailuresInARow)
                {
                    Log.Error("The GDI screen copy keeps failing; the mirror pauses and is tried again at the next change (curtain, mode or monitor).");
                    NotifyMirrorProblem();
                    return;
                }

                MonitorInfo current = _services.Monitors.Find(monitor.DeviceName) ?? monitor;
                _monitor = current;
                StartBackend(current, allowWgc: false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Recovering the screen mirror failed.", ex);
        }
    }

    // ------------------------------------------------------------------ reacting to changes

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (!e.Affects(SettingsSection.ShareWindow))
        {
            return;
        }

        try
        {
            ShareWindowSettings options = _services.Settings.Current.ShareWindow;
            _backend?.Configure(options.FramesPerSecond, options.ShowCursor);
        }
        catch (Exception ex)
        {
            Log.Error("Could not apply the Share Window options to the screen mirror.", ex);
        }
    }

    private void OnMonitorsChanged(object? sender, EventArgs e)
    {
        try
        {
            MonitorInfo? old = _monitor;
            if (_backend is null || old is null)
            {
                return;
            }

            // Same monitor, new resolution or position: start again with the new numbers.
            // (If the monitor is gone, the Share Window service picks another one.)
            MonitorInfo? current = _services.Monitors.Find(old.DeviceName);
            if (current is not null && !Equals(current, old))
            {
                StartMirror(current);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not adapt the screen mirror to the monitor change.", ex);
        }
    }

    // ------------------------------------------------------------------ helpers

    private void RaiseMirrorSourceChanged()
    {
        EventHandler? handlers = MirrorSourceChanged;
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
                Log.Error("A screen mirror listener failed.", ex);
            }
        }
    }

    private void NotifyMirrorProblem()
    {
        if (_mirrorProblemShown)
        {
            return;
        }

        _mirrorProblemShown = true;
        Notify("The screen could not be mirrored, so the Share Window stays black. " +
               "Details are in app.log in the ScreenCurtain settings folder.");
    }

    private void Notify(string text)
    {
        try
        {
            _services.Notifier?.Notify("ScreenCurtain", text, true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show a capture message.", ex);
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
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Monitors.MonitorsChanged -= OnMonitorsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the capture service.", ex);
        }

        StopBackend();
        _monitor = null;
        _bitmap = null;
    }
}
