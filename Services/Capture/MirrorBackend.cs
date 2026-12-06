using System;

namespace ScreenCurtain.Services.Capture;

/// <summary>
/// One way of filming a monitor for the Share Window. There are two: Windows.Graphics.Capture
/// (fast, done by the graphics card) and GDI (the older method that works everywhere).
/// </summary>
internal interface IMirrorBackend : IDisposable
{
    /// <summary>"Windows.Graphics.Capture" or "GDI".</summary>
    string Name { get; }

    /// <summary>Starts filming. Throws when this method cannot be used on this PC.</summary>
    void Start();

    /// <summary>Changes speed and mouse pointer visibility while running.</summary>
    void Configure(int framesPerSecond, bool showCursor);

    /// <summary>True = deliver no pictures for now (the "Freeze" cover), using as little CPU as possible.</summary>
    void SetPaused(bool paused);
}

/// <summary>Where a capture method hands over its pictures. Both methods may be called from any thread.</summary>
internal interface IMirrorFrameTarget
{
    /// <summary>
    /// A new picture: 4 bytes per pixel (blue, green, red, unused), top row first, no padding.
    /// The sender must leave <paramref name="pixels"/> alone until <paramref name="completed"/>
    /// has been called (it is called exactly once, also when the picture was thrown away).
    /// </summary>
    void SubmitFrame(IMirrorBackend source, byte[] pixels, int width, int height, Action completed);

    /// <summary>The capture method stopped working and should be replaced.</summary>
    void ReportFailure(IMirrorBackend source, string what, Exception? exception);
}

/// <summary>Writes a repeating problem to the log only now and then, instead of 30 times per second.</summary>
internal sealed class LogThrottle
{
    private readonly long _minTicksBetween;
    private readonly object _gate = new();
    private long _lastTicks;
    private int _suppressed;

    public LogThrottle(TimeSpan minimumGap)
    {
        _minTicksBetween = minimumGap.Ticks;
    }

    public void Error(string message, Exception? exception = null)
    {
        int skipped;
        lock (_gate)
        {
            long now = DateTime.UtcNow.Ticks;
            if (_lastTicks != 0 && now - _lastTicks < _minTicksBetween)
            {
                _suppressed++;
                return;
            }

            _lastTicks = now;
            skipped = _suppressed;
            _suppressed = 0;
        }

        Log.Error(skipped > 0 ? $"{message} (and {skipped} more times)" : message, exception);
    }
}
