using System;
using System.Diagnostics;
using System.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services.Capture;

/// <summary>
/// The fallback way of filming a monitor: copies the screen with GDI on its own background
/// thread, at the chosen number of pictures per second. Slower than Windows.Graphics.Capture,
/// but it works on every PC. While paused or stopped it uses no CPU.
/// </summary>
internal sealed class GdiCapture : IMirrorBackend
{
    private readonly MonitorInfo _monitor;
    private readonly IMirrorFrameTarget _target;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Action _frameCompleted;
    private readonly LogThrottle _log = new(TimeSpan.FromSeconds(30));

    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _paused;
    private volatile bool _showCursor;
    private volatile int _intervalMs;
    private int _frameInFlight; // 1 while the UI thread still works with the last picture
    private int _disposed;

    public GdiCapture(MonitorInfo monitor, IMirrorFrameTarget target, int framesPerSecond, bool showCursor)
    {
        _monitor = monitor;
        _target = target;
        _frameCompleted = OnFrameCompleted;
        Configure(framesPerSecond, showCursor);
    }

    public string Name => "GDI";

    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        if (_monitor.Width <= 0 || _monitor.Height <= 0)
        {
            throw new InvalidOperationException($"{_monitor.DisplayName} has no usable size.");
        }

        _thread = new Thread(Run)
        {
            IsBackground = true, // never keeps the app alive on exit
            Name = "ScreenCurtain screen copy"
        };
        _thread.Start();
    }

    public void Configure(int framesPerSecond, bool showCursor)
    {
        int fps = Math.Clamp(framesPerSecond, 1, 60);
        _intervalMs = Math.Max(1, 1000 / fps);
        _showCursor = showCursor;
        Wake();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        Wake();
    }

    private void OnFrameCompleted()
    {
        Interlocked.Exchange(ref _frameInFlight, 0);
    }

    private void Wake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Already stopped.
        }
    }

    /// <summary>The background thread: copy, hand over, wait for the next turn.</summary>
    private void Run()
    {
        ScreenGrabber? grabber = null;
        bool timerRaised = false;

        try
        {
            grabber = new ScreenGrabber(_monitor.Width, _monitor.Height);
            var pixels = new byte[grabber.ByteCount];

            // Windows normally wakes threads only every 15 ms, too coarse for 30 pictures per second.
            // Finer timing is requested only while this thread runs.
            try
            {
                timerRaised = CaptureNative.timeBeginPeriod(1) == 0;
            }
            catch (Exception)
            {
                timerRaised = false;
            }

            var clock = Stopwatch.StartNew();
            int failuresInARow = 0;

            while (!_stop)
            {
                if (_paused)
                {
                    _wake.WaitOne(); // sleeps without using CPU until something changes
                    continue;
                }

                long started = clock.ElapsedMilliseconds;

                // Skip this turn while the previous picture is still being shown: never queue up.
                if (Volatile.Read(ref _frameInFlight) == 0)
                {
                    if (grabber.Grab(_monitor.X, _monitor.Y, _showCursor))
                    {
                        failuresInARow = 0;
                        grabber.CopyTo(pixels);
                        Interlocked.Exchange(ref _frameInFlight, 1);
                        _target.SubmitFrame(this, pixels, grabber.Width, grabber.Height, _frameCompleted);
                    }
                    else
                    {
                        // Normal while the lock screen or an administrator prompt is showing.
                        failuresInARow++;
                        if (failuresInARow == 1)
                        {
                            _log.Error($"The screen of {_monitor.DisplayName} could not be copied right now; trying again.");
                        }
                    }
                }

                int wait = failuresInARow > 5
                    ? 500 // something is in the way: retry slowly instead of spinning
                    : _intervalMs - (int)(clock.ElapsedMilliseconds - started);
                if (wait > 0)
                {
                    _wake.WaitOne(wait);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_stop)
            {
                _target.ReportFailure(this, "The GDI screen copy stopped", ex);
            }
        }
        finally
        {
            if (timerRaised)
            {
                try
                {
                    CaptureNative.timeEndPeriod(1);
                }
                catch (Exception)
                {
                    // Nothing to undo then.
                }
            }

            grabber?.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop = true;
        Wake();

        try
        {
            // One screen copy takes a few hundredths of a second at most. If the thread is slower
            // than that for some reason, it still ends by itself and cleans up after itself.
            Thread? thread = _thread;
            if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                thread.Join(400);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Waiting for the screen copy thread failed.", ex);
        }

        // The wake-up signal is deliberately not disposed: the thread may still be using it.
    }
}
