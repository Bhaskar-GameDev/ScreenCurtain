#if WGC
// This whole file is only compiled in the normal build (UseWgc=true in ScreenCurtain.csproj).
// The compatibility build leaves it out, and Mode 2 then always uses GdiCapture.
//
// CA1416 ("only available on newer Windows") is switched off for this file on purpose: every
// newer feature used below is checked with ApiInformation at run time before it is touched.
#pragma warning disable CA1416
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services.Capture;

/// <summary>
/// Films a monitor with Windows.Graphics.Capture, the modern Windows screen recording API
/// (the graphics card does the work, so it is smooth and light on the CPU).
/// Windows sends a picture whenever the screen changed; this class copies the newest one into
/// memory at the chosen number of pictures per second and hands it over.
/// Any problem is reported through <see cref="IMirrorFrameTarget.ReportFailure"/>, and the
/// capture service then switches to the GDI method.
/// </summary>
internal sealed class WgcCapture : IMirrorBackend
{
    // Three pictures can be "in use" at once: one being copied, the newest one waiting for its
    // turn, and one free for Windows to draw the next change into. With fewer, the very last
    // change before the screen goes quiet could get lost and the mirror would show an old picture.
    private const int BufferCount = 3;

    private const string SessionTypeName = "Windows.Graphics.Capture.GraphicsCaptureSession";

    private readonly MonitorInfo _monitor;
    private readonly IMirrorFrameTarget _target;
    private readonly object _gate = new();
    private readonly Action _frameCompleted;
    private readonly Timer _pumpTimer;
    private readonly Timer _watchdog;

    // Kept in a field: Windows holds this handler for as long as the capture item lives.
    private readonly TypedEventHandler<GraphicsCaptureItem, object> _itemClosed;

    private IDirect3DDevice? _device;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _poolSize;

    private Direct3D11CaptureFrame? _pending; // newest picture from Windows that was not copied yet
    private bool _busy;                       // a picture is being copied or shown
    private bool _stopped;
    private bool _paused;
    private bool _showCursor;
    private double _intervalMs;
    private long _lastFrameTimestamp;
    private byte[] _pixels = Array.Empty<byte>();
    private int _failed;
    private int _resizesInARow;
    private volatile bool _gotFrame;

    public WgcCapture(MonitorInfo monitor, IMirrorFrameTarget target, int framesPerSecond, bool showCursor)
    {
        _monitor = monitor;
        _target = target;
        _frameCompleted = OnFrameCompleted;
        _itemClosed = OnItemClosed;
        _showCursor = showCursor;
        _intervalMs = 1000.0 / Math.Clamp(framesPerSecond, 1, 60);
        _pumpTimer = new Timer(OnPumpTimer, null, Timeout.Infinite, Timeout.Infinite);
        _watchdog = new Timer(OnWatchdog, null, Timeout.Infinite, Timeout.Infinite);
    }

    public string Name => "Windows.Graphics.Capture";

    /// <summary>True when this Windows version offers the capture API at all. Never throws.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsAvailable()
    {
        try
        {
            return GraphicsCaptureSession.IsSupported();
        }
        catch (Exception ex)
        {
            Log.Warn($"Windows.Graphics.Capture is not available here: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ start

    public void Start()
    {
        if (_monitor.Width <= 0 || _monitor.Height <= 0)
        {
            throw new InvalidOperationException($"{_monitor.DisplayName} has no usable size.");
        }

        var center = new CaptureNative.POINT(_monitor.X + (_monitor.Width / 2), _monitor.Y + (_monitor.Height / 2));
        IntPtr monitorHandle = CaptureNative.MonitorFromPoint(center, CaptureNative.MONITOR_DEFAULTTONULL);
        if (monitorHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Windows does not know {_monitor.DisplayName} (any more).");
        }

        _device = CreateDevice();
        _item = CreateItemForMonitor(monitorHandle);

        // Windows closes the capture item when the monitor goes away or it ends the capture.
        // Without this, no further picture would ever arrive and the mirror would silently show
        // the last one for ever; this way the GDI method takes over.
        _item.Closed += _itemClosed;

        SizeInt32 size = _item.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("The monitor reported an empty size.");
        }

        _poolSize = size;
        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _device, DirectXPixelFormat.B8G8R8A8UIntNormalized, BufferCount, size);
        _framePool.FrameArrived += OnFrameArrived;

        _session = _framePool.CreateCaptureSession(_item);
        ApplyCursorSetting(_session, _showCursor);
        TryRemoveBorder(_session);
        _session.StartCapture();

        // Windows sends a first picture right away. If nothing arrives at all, this method does
        // not work on this PC (seen with some remote sessions and drivers): give up on it.
        _watchdog.Change(3000, Timeout.Infinite);
    }

    /// <summary>Creates the graphics device Windows needs for capturing (real graphics card first, software as plan B).</summary>
    private static IDirect3DDevice CreateDevice()
    {
        IntPtr d3dDevice = IntPtr.Zero;
        IntPtr d3dContext = IntPtr.Zero;
        IntPtr dxgiDevice = IntPtr.Zero;
        IntPtr inspectable = IntPtr.Zero;

        try
        {
            int hr = CaptureNative.D3D11CreateDevice(IntPtr.Zero, CaptureNative.D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero,
                CaptureNative.D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0, CaptureNative.D3D11_SDK_VERSION,
                out d3dDevice, out _, out d3dContext);

            if (hr < 0 || d3dDevice == IntPtr.Zero)
            {
                ReleaseIfSet(ref d3dDevice);
                ReleaseIfSet(ref d3dContext);

                hr = CaptureNative.D3D11CreateDevice(IntPtr.Zero, CaptureNative.D3D_DRIVER_TYPE_WARP, IntPtr.Zero,
                    CaptureNative.D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0, CaptureNative.D3D11_SDK_VERSION,
                    out d3dDevice, out _, out d3dContext);
            }

            if (hr < 0 || d3dDevice == IntPtr.Zero)
            {
                throw new InvalidOperationException($"No graphics device could be created (0x{hr:X8}).");
            }

            Guid dxgiId = CaptureNative.IID_IDXGIDevice;
            hr = Marshal.QueryInterface(d3dDevice, ref dxgiId, out dxgiDevice);
            if (hr < 0 || dxgiDevice == IntPtr.Zero)
            {
                throw new InvalidOperationException($"The graphics device has no DXGI interface (0x{hr:X8}).");
            }

            hr = CaptureNative.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectable);
            if (hr < 0 || inspectable == IntPtr.Zero)
            {
                throw new InvalidOperationException($"The graphics device could not be handed to Windows capture (0x{hr:X8}).");
            }

            // The WinRT object keeps its own reference; the raw pointers are released below.
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            ReleaseIfSet(ref inspectable);
            ReleaseIfSet(ref dxgiDevice);
            ReleaseIfSet(ref d3dContext);
            ReleaseIfSet(ref d3dDevice);
        }
    }

    private static void ReleaseIfSet(ref IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
        {
            Marshal.Release(pointer);
            pointer = IntPtr.Zero;
        }
    }

    /// <summary>Asks Windows for the "capture this monitor" object (there is no picker dialog this way).</summary>
    private static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitorHandle)
    {
        IGraphicsCaptureItemInterop interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        Guid itemId = CaptureNative.IID_IGraphicsCaptureItem;
        IntPtr pointer = interop.CreateForMonitor(monitorHandle, ref itemId);
        if (pointer == IntPtr.Zero)
        {
            throw new InvalidOperationException("Windows returned no capture object for the monitor.");
        }

        try
        {
            return GraphicsCaptureItem.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private static void ApplyCursorSetting(GraphicsCaptureSession session, bool showCursor)
    {
        try
        {
            if (ApiInformation.IsPropertyPresent(SessionTypeName, "IsCursorCaptureEnabled"))
            {
                session.IsCursorCaptureEnabled = showCursor;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"The mouse pointer option could not be applied to the capture: {ex.Message}");
        }
    }

    /// <summary>
    /// Windows 11 can capture without the colored border around the monitor.
    /// Windows 10 always draws it; nothing can be done about that from an app.
    /// </summary>
    private static void TryRemoveBorder(GraphicsCaptureSession session)
    {
        try
        {
            if (!ApiInformation.IsPropertyPresent(SessionTypeName, "IsBorderRequired"))
            {
                return;
            }

            try
            {
                if (ApiInformation.IsTypePresent("Windows.Graphics.Capture.GraphicsCaptureAccess"))
                {
                    // Windows wants to be asked first; the answer is not needed here.
                    _ = GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Asking for border-free capture failed: {ex.Message}");
            }

            session.IsBorderRequired = false;
        }
        catch (Exception ex)
        {
            Log.Warn($"The capture border could not be switched off: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ options

    public void Configure(int framesPerSecond, bool showCursor)
    {
        GraphicsCaptureSession? session;
        bool cursorChanged;
        lock (_gate)
        {
            _intervalMs = 1000.0 / Math.Clamp(framesPerSecond, 1, 60);
            cursorChanged = _showCursor != showCursor;
            _showCursor = showCursor;
            session = _stopped ? null : _session;
        }

        if (cursorChanged && session is not null)
        {
            ApplyCursorSetting(session, showCursor);
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            _paused = paused;
        }

        if (!paused)
        {
            Pump(); // show the newest picture that arrived while paused
        }
    }

    // ------------------------------------------------------------------ pictures

    /// <summary>Called by Windows (on one of its own threads) whenever the screen changed.</summary>
    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            Direct3D11CaptureFrame? frame = sender.TryGetNextFrame();
            if (frame is null)
            {
                return;
            }

            _gotFrame = true;

            // Only the newest picture matters: an older one that is still waiting is given back.
            Direct3D11CaptureFrame? replaced;
            lock (_gate)
            {
                if (_stopped)
                {
                    replaced = frame;
                }
                else
                {
                    replaced = _pending;
                    _pending = frame;
                }
            }

            replaced?.Dispose();
            Pump();
        }
        catch (Exception ex)
        {
            Fail("Receiving a picture from Windows failed", ex);
        }
    }

    private void OnPumpTimer(object? state) => Pump();

    /// <summary>Starts copying the waiting picture if it is time for the next one and nothing else is in progress.</summary>
    private void Pump()
    {
        try
        {
            Direct3D11CaptureFrame frame;
            lock (_gate)
            {
                if (_stopped || _paused || _busy || _pending is null)
                {
                    return;
                }

                long now = Stopwatch.GetTimestamp();
                double sinceLast = (now - _lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
                if (_lastFrameTimestamp != 0 && sinceLast < _intervalMs - 1.0)
                {
                    // Too early for the chosen speed: come back when it is time.
                    int wait = Math.Max(1, (int)Math.Ceiling(_intervalMs - sinceLast));
                    _pumpTimer.Change(wait, Timeout.Infinite);
                    return;
                }

                frame = _pending;
                _pending = null;
                _busy = true;
                _lastFrameTimestamp = now;
            }

            // Always on a pool thread, so the copy below never runs on the UI thread.
            _ = Task.Run(() => ProcessFrameAsync(frame));
        }
        catch (ObjectDisposedException)
        {
            // Stopped in the meantime.
        }
        catch (Exception ex)
        {
            Fail("Scheduling the next picture failed", ex);
        }
    }

    /// <summary>Copies one picture from the graphics card into memory and hands it to the capture service.</summary>
    private async Task ProcessFrameAsync(Direct3D11CaptureFrame frame)
    {
        bool handedOver = false;
        try
        {
            SoftwareBitmap? bitmap = null;
            bool resized = false;
            SizeInt32 contentSize;

            try
            {
                contentSize = frame.ContentSize;
                resized = contentSize.Width > 0 && contentSize.Height > 0 &&
                          (contentSize.Width != _poolSize.Width || contentSize.Height != _poolSize.Height);

                // Safety net: if adapting to a new size does not settle after a few tries,
                // show the pictures as they come rather than showing nothing at all.
                if (resized && _resizesInARow >= 5)
                {
                    resized = false;
                }

                if (!resized)
                {
                    bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Premultiplied);
                }
            }
            finally
            {
                frame.Dispose(); // every picture must be given back to Windows
            }

            if (resized)
            {
                // The monitor's resolution changed: Windows needs new buffers of the new size.
                Direct3D11CaptureFramePool? pool;
                IDirect3DDevice? device;
                lock (_gate)
                {
                    pool = _stopped ? null : _framePool;
                    device = _device;
                }

                if (pool is not null && device is not null)
                {
                    _resizesInARow++;
                    pool.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, BufferCount, contentSize);
                    _poolSize = contentSize;
                }

                return;
            }

            if (contentSize.Width == _poolSize.Width && contentSize.Height == _poolSize.Height)
            {
                _resizesInARow = 0;
            }

            if (bitmap is null)
            {
                return;
            }

            int width;
            int height;
            using (bitmap)
            {
                width = bitmap.PixelWidth;
                height = bitmap.PixelHeight;
                if (width <= 0 || height <= 0)
                {
                    return;
                }

                int needed = checked(width * height * 4);
                if (_pixels.Length != needed)
                {
                    _pixels = new byte[needed];
                }

                bitmap.CopyToBuffer(_pixels.AsBuffer());
            }

            lock (_gate)
            {
                if (_stopped)
                {
                    return;
                }
            }

            handedOver = true;
            _target.SubmitFrame(this, _pixels, width, height, _frameCompleted);
        }
        catch (Exception ex)
        {
            Fail("Copying a picture of the screen failed", ex);
        }
        finally
        {
            if (!handedOver)
            {
                OnFrameCompleted();
            }
        }
    }

    /// <summary>The last picture is done (shown or dropped): the next one may be copied.</summary>
    private void OnFrameCompleted()
    {
        lock (_gate)
        {
            _busy = false;
        }

        Pump();
    }

    /// <summary>Windows ended this capture (monitor unplugged, session change): hand over to GDI.</summary>
    private void OnItemClosed(GraphicsCaptureItem sender, object args) =>
        Fail("Windows closed the screen capture", null);

    private void OnWatchdog(object? state)
    {
        if (!_gotFrame)
        {
            Fail("Windows.Graphics.Capture started but delivered no picture", null);
        }
    }

    private void Fail(string what, Exception? exception)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return; // errors while shutting down are expected and harmless
            }
        }

        if (Interlocked.Exchange(ref _failed, 1) == 0)
        {
            _target.ReportFailure(this, what, exception);
        }
    }

    // ------------------------------------------------------------------ stop

    public void Dispose()
    {
        Direct3D11CaptureFrame? pending;
        GraphicsCaptureSession? session;
        Direct3D11CaptureFramePool? pool;
        IDirect3DDevice? device;
        GraphicsCaptureItem? item;

        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            pending = _pending;
            _pending = null;
            session = _session;
            _session = null;
            pool = _framePool;
            _framePool = null;
            device = _device;
            _device = null;
            item = _item;
            _item = null;
        }

        SafeDispose(_pumpTimer);
        SafeDispose(_watchdog);
        SafeDispose(pending);

        try
        {
            if (pool is not null)
            {
                pool.FrameArrived -= OnFrameArrived;
            }

            if (item is not null)
            {
                item.Closed -= _itemClosed;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Detaching from the capture failed: {ex.Message}");
        }

        SafeDispose(session);
        SafeDispose(pool);
        SafeDispose(device);
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn($"Releasing a capture object failed: {ex.Message}");
        }
    }
}
#endif
