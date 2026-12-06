using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services.Capture;

/// <summary>
/// Copies a part of the screen into memory with GDI (the classic Windows drawing API).
/// Holds the Windows drawing objects for one picture size; create, use and dispose it on the
/// same thread. Always dispose it: these objects are not cleaned up automatically.
/// </summary>
internal sealed class ScreenGrabber : IDisposable
{
    private IntPtr _screenDc;
    private IntPtr _memoryDc;
    private IntPtr _bitmap;
    private IntPtr _previousBitmap;
    private IntPtr _bits;

    // The mouse pointer's "hot spot" is looked up only when the pointer shape changes.
    private IntPtr _lastCursor;
    private int _hotspotX;
    private int _hotspotY;

    public ScreenGrabber(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 268_000_000L)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Unusable picture size {width} x {height}.");
        }

        Width = width;
        Height = height;

        try
        {
            _screenDc = CaptureNative.GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero)
            {
                throw new InvalidOperationException("Windows did not give access to the screen (GetDC).");
            }

            _memoryDc = CaptureNative.CreateCompatibleDC(_screenDc);
            if (_memoryDc == IntPtr.Zero)
            {
                throw new InvalidOperationException("Windows could not create a drawing surface (CreateCompatibleDC).");
            }

            var info = new CaptureNative.BITMAPINFO();
            info.bmiHeader.biSize = (uint)Marshal.SizeOf<CaptureNative.BITMAPINFOHEADER>();
            info.bmiHeader.biWidth = width;
            info.bmiHeader.biHeight = -height; // negative = top row first, like WPF expects
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            info.bmiHeader.biCompression = CaptureNative.BI_RGB;

            _bitmap = CaptureNative.CreateDIBSection(_memoryDc, ref info, CaptureNative.DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                throw new InvalidOperationException($"Windows could not create a {width} x {height} picture (CreateDIBSection).");
            }

            _previousBitmap = CaptureNative.SelectObject(_memoryDc, _bitmap);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Number of bytes of one picture (4 per pixel).</summary>
    public int ByteCount => Width * Height * 4;

    /// <summary>
    /// Copies the screen area that starts at (<paramref name="screenX"/>, <paramref name="screenY"/>)
    /// and has this grabber's size. Returns false when Windows refuses (for example while the
    /// lock screen or a "run as administrator" prompt is showing).
    /// </summary>
    public bool Grab(int screenX, int screenY, bool drawCursor)
    {
        if (_memoryDc == IntPtr.Zero)
        {
            return false;
        }

        bool ok = CaptureNative.BitBlt(_memoryDc, 0, 0, Width, Height, _screenDc, screenX, screenY,
            CaptureNative.SRCCOPY | CaptureNative.CAPTUREBLT);

        if (ok && drawCursor)
        {
            DrawCursor(screenX, screenY);
        }

        return ok;
    }

    /// <summary>Like <see cref="Grab"/>, but shrinks a larger screen area into this grabber's size.</summary>
    public bool GrabScaled(int screenX, int screenY, int sourceWidth, int sourceHeight)
    {
        if (_memoryDc == IntPtr.Zero || sourceWidth <= 0 || sourceHeight <= 0)
        {
            return false;
        }

        CaptureNative.SetStretchBltMode(_memoryDc, CaptureNative.HALFTONE);
        CaptureNative.SetBrushOrgEx(_memoryDc, 0, 0, IntPtr.Zero);
        return CaptureNative.StretchBlt(_memoryDc, 0, 0, Width, Height, _screenDc, screenX, screenY,
            sourceWidth, sourceHeight, CaptureNative.SRCCOPY | CaptureNative.CAPTUREBLT);
    }

    /// <summary>Copies the last grabbed picture into <paramref name="destination"/> (at least ByteCount long).</summary>
    public void CopyTo(byte[] destination)
    {
        if (_bits == IntPtr.Zero)
        {
            throw new ObjectDisposedException(nameof(ScreenGrabber));
        }
        if (destination.Length < ByteCount)
        {
            throw new ArgumentException("The buffer is too small for the picture.", nameof(destination));
        }

        Marshal.Copy(_bits, destination, 0, ByteCount);
    }

    /// <summary>Screen copies do not contain the mouse pointer, so it is painted on afterwards.</summary>
    private void DrawCursor(int screenX, int screenY)
    {
        try
        {
            var info = new CaptureNative.CURSORINFO { cbSize = Marshal.SizeOf<CaptureNative.CURSORINFO>() };
            if (!CaptureNative.GetCursorInfo(ref info) ||
                (info.flags & CaptureNative.CURSOR_SHOWING) == 0 ||
                info.hCursor == IntPtr.Zero)
            {
                return;
            }

            if (info.hCursor != _lastCursor)
            {
                _lastCursor = info.hCursor;
                _hotspotX = 0;
                _hotspotY = 0;

                if (CaptureNative.GetIconInfo(info.hCursor, out CaptureNative.ICONINFO icon))
                {
                    _hotspotX = icon.xHotspot;
                    _hotspotY = icon.yHotspot;

                    // GetIconInfo hands out two bitmaps that must be given back.
                    if (icon.hbmMask != IntPtr.Zero)
                    {
                        CaptureNative.DeleteObject(icon.hbmMask);
                    }
                    if (icon.hbmColor != IntPtr.Zero)
                    {
                        CaptureNative.DeleteObject(icon.hbmColor);
                    }
                }
            }

            int x = info.ptScreenPos.X - screenX - _hotspotX;
            int y = info.ptScreenPos.Y - screenY - _hotspotY;
            if (x < -256 || y < -256 || x > Width || y > Height)
            {
                return; // the pointer is on another monitor
            }

            CaptureNative.DrawIconEx(_memoryDc, x, y, info.hCursor, 0, 0, 0, IntPtr.Zero, CaptureNative.DI_NORMAL);
        }
        catch (Exception)
        {
            // A missing pointer is not worth interrupting the picture for.
        }
    }

    public void Dispose()
    {
        try
        {
            if (_memoryDc != IntPtr.Zero && _previousBitmap != IntPtr.Zero)
            {
                CaptureNative.SelectObject(_memoryDc, _previousBitmap);
            }
            if (_bitmap != IntPtr.Zero)
            {
                CaptureNative.DeleteObject(_bitmap);
            }
            if (_memoryDc != IntPtr.Zero)
            {
                CaptureNative.DeleteDC(_memoryDc);
            }
            if (_screenDc != IntPtr.Zero)
            {
                CaptureNative.ReleaseDC(IntPtr.Zero, _screenDc);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Releasing screen-copy resources failed.", ex);
        }
        finally
        {
            _previousBitmap = IntPtr.Zero;
            _bitmap = IntPtr.Zero;
            _bits = IntPtr.Zero;
            _memoryDc = IntPtr.Zero;
            _screenDc = IntPtr.Zero;
        }
    }

    /// <summary>
    /// One screenshot of a monitor as a finished (frozen) picture that any thread may use, or null
    /// if it failed. With <paramref name="maxWidth"/> &gt; 0 a wider monitor is shrunk to that
    /// width, which is plenty for the small previews and saves memory.
    /// </summary>
    public static BitmapSource? Capture(MonitorInfo monitor, int maxWidth = 0)
    {
        ScreenGrabber? grabber = null;
        try
        {
            if (monitor.Width <= 0 || monitor.Height <= 0)
            {
                return null;
            }

            int width = monitor.Width;
            int height = monitor.Height;
            bool scaled = maxWidth > 0 && width > maxWidth;
            if (scaled)
            {
                height = Math.Max(1, (int)Math.Round((double)height * maxWidth / width));
                width = maxWidth;
            }

            grabber = new ScreenGrabber(width, height);
            bool ok = scaled
                ? grabber.GrabScaled(monitor.X, monitor.Y, monitor.Width, monitor.Height)
                : grabber.Grab(monitor.X, monitor.Y, drawCursor: false);
            if (!ok)
            {
                Log.Warn($"Windows refused a screenshot of {monitor.DisplayName} (error {Marshal.GetLastWin32Error()}).");
                return null;
            }

            var pixels = new byte[grabber.ByteCount];
            grabber.CopyTo(pixels);

            // Bgr32 ignores the fourth byte, which GDI leaves undefined (it is not a real alpha value).
            BitmapSource picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not take a screenshot of {monitor.DisplayName}.", ex);
            return null;
        }
        finally
        {
            grabber?.Dispose();
        }
    }
}
