using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels;

namespace ScreenCurtain.Views;

/// <summary>
/// The Mode 2 "Share Window": a normal window that shows a live copy of one monitor. The user
/// shares THIS window in Discord / Google Meet. When the curtain is on, only this copy is
/// covered, while the real screen stays usable. ShareWindowService decides what it shows;
/// this class does the drawing and the window handling.
/// </summary>
public partial class ShareWindow : Window
{
    private static readonly Brush PlaceholderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x20, 0x22, 0x26)));
    private static readonly Brush PlaceholderBorderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x44)));
    private static readonly Brush PlaceholderTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xAA)));

    private readonly BlurEffect _coverBlur = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
    private readonly BlurEffect _maskBlur = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
    private readonly ScaleTransform _blurScale = new(1.0, 1.0);
    private readonly DispatcherTimer _selfViewTimer;
    private readonly List<MaskSpec> _masks = new();
    private List<NativeMethods.RECT> _visibleParts = new();

    private IntPtr _hwnd;
    private HwndSource? _source;
    private bool _allowClose;
    private bool _inSizeMove;
    private bool _userSized;
    private bool _keepBehind;
    private int _clientWidth = 1280;
    private int _clientHeight = 720;
    private bool _sizeWarningLogged;

    private MonitorInfo? _monitor;
    private ImageSource? _liveSource;
    private BitmapSource? _activationFrame;
    private bool _curtainOn;
    private bool _showingFrozen;
    private int _stageWidth = 1920;
    private int _stageHeight = 1080;

    /// <param name="curtainAlreadyOn">
    /// True when the window opens while the curtain is on. There is then no "last picture before
    /// the curtain dropped", so the Freeze cover shows the solid color instead.
    /// </param>
    public ShareWindow(bool curtainAlreadyOn)
    {
        InitializeComponent();

        _curtainOn = curtainAlreadyOn;
        MirrorGroup.RenderTransform = _blurScale;
        BlurMaskImage.Effect = _maskBlur;

        // A few times per second: where is this window itself visible on the mirrored monitor?
        _selfViewTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _selfViewTimer.Tick += (_, _) => UpdateSelfView();

        LocationChanged += (_, _) => UpdateSelfView();
        SizeChanged += (_, _) => UpdateSelfView();
        Deactivated += (_, _) => OnDeactivatedCore();
        StateChanged += (_, _) => OnWindowStateChanged();
    }

    /// <summary>The user clicked the X button.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The window got minimized (it restores itself right away).</summary>
    public event EventHandler? MinimizedByUser;

    /// <summary>The user dragged the window border: the new size of the picture area in real pixels.</summary>
    public event Action<int, int>? ClientSizeChosen;

    /// <summary>The element that holds everything viewers receive (used for the dashboard preview).</summary>
    public Visual ContentVisual => ContentRoot;

    /// <summary>True while the Freeze cover shows the picture from the moment the curtain dropped.</summary>
    public bool IsShowingFrozenFrame => _showingFrozen;

    // ------------------------------------------------------------------ window handling

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            _hwnd = new WindowInteropHelper(this).Handle;

            // No minimize button: a minimized window stops updating, and viewers would get a frozen picture.
            long style = CaptureNative.GetWindowStyle(_hwnd);
            CaptureNative.SetWindowStyle(_hwnd, style & ~CaptureNative.WS_MINIMIZEBOX);

            _source = HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(WndProc);
        }
        catch (Exception ex)
        {
            Log.Error("Preparing the Share Window failed (it should still work).", ex);
        }
    }

    /// <summary>
    /// Shows the window with its top-left corner at (<paramref name="x"/>, <paramref name="y"/>)
    /// and a picture area of the given size, all in real pixels, without taking the keyboard focus.
    /// </summary>
    public void Open(int x, int y, int clientWidth, int clientHeight, bool keepBehind)
    {
        _keepBehind = keepBehind;
        _clientWidth = clientWidth;
        _clientHeight = clientHeight;

        _hwnd = new WindowInteropHelper(this).EnsureHandle();

        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | CaptureNative.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        ApplyClientSize();

        if (_keepBehind)
        {
            // Already behind everything when it appears, so it does not flash up over the app in use.
            PushToBottom();
        }

        Show();

        // Landing on a monitor with different scaling makes Windows resize the window once: check again.
        ApplyClientSize();

        if (_keepBehind)
        {
            SendToBack();
        }

        _selfViewTimer.Start();
        UpdateSelfView();
    }

    /// <summary>Changes the size of the picture area (real pixels).</summary>
    public void SetClientSize(int width, int height)
    {
        _clientWidth = width;
        _clientHeight = height;
        ApplyClientSize();
    }

    public void SetKeepBehind(bool keepBehind)
    {
        bool turnedOn = keepBehind && !_keepBehind;
        _keepBehind = keepBehind;
        if (turnedOn && !IsActive)
        {
            SendToBack();
        }
    }

    /// <summary>Makes the picture area (the window without title bar and borders) exactly the wanted size.</summary>
    private void ApplyClientSize()
    {
        try
        {
            if (_hwnd == IntPtr.Zero || WindowState != WindowState.Normal)
            {
                return; // applied again when the window is back to its normal state
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT window) ||
                    !CaptureNative.GetClientRect(_hwnd, out NativeMethods.RECT client))
                {
                    return;
                }

                int clientWidth = client.Right - client.Left;
                int clientHeight = client.Bottom - client.Top;
                if (clientWidth == _clientWidth && clientHeight == _clientHeight)
                {
                    return;
                }

                int width = (window.Right - window.Left) + (_clientWidth - clientWidth);
                int height = (window.Bottom - window.Top) + (_clientHeight - clientHeight);
                NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, width, height,
                    NativeMethods.SWP_NOMOVE | CaptureNative.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }

            // Windows does not allow a window larger than the screen area. The picture is then
            // simply scaled to the size the window got.
            if (!_sizeWarningLogged)
            {
                _sizeWarningLogged = true;
                Log.Warn($"The Share Window could not be made exactly {_clientWidth} x {_clientHeight} pixels (larger than the screen allows?).");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Sizing the Share Window failed.", ex);
        }
    }

    /// <summary>Puts the window behind all other windows without activating anything. It keeps updating there.</summary>
    public void SendToBack()
    {
        try
        {
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                PushToBottom();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not move the Share Window behind the other windows.", ex);
        }
    }

    private void PushToBottom()
    {
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(_hwnd, CaptureNative.HWND_BOTTOM, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    /// <summary>Brings the window to the front so the user can find it. It goes back behind when another window is clicked.</summary>
    public void BringForward()
    {
        try
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(_hwnd, CaptureNative.HWND_TOP, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
            }

            Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Could not bring the Share Window to the front.", ex);
        }
    }

    /// <summary>The window rectangle in real pixels (to reopen it at the same place), or null.</summary>
    public (int X, int Y)? GetPosition()
    {
        try
        {
            if (_hwnd != IntPtr.Zero && WindowState == WindowState.Normal &&
                NativeMethods.GetWindowRect(_hwnd, out NativeMethods.RECT rect))
            {
                return (rect.Left, rect.Top);
            }
        }
        catch (Exception)
        {
            // Not important.
        }

        return null;
    }

    public void CloseForGood()
    {
        _allowClose = true;
        _selfViewTimer.Stop();

        try
        {
            _source?.RemoveHook(WndProc);
        }
        catch (Exception)
        {
            // The window is going away anyway.
        }

        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose && !App.IsExiting)
        {
            // The X button does not close the window directly: it asks to leave Mode 2, and the
            // service then closes the window. This keeps "window open" and "Mode 2" in step.
            // At exit the window must simply close (and the mode must stay as it is).
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    Log.Error("Handling the Share Window's close button failed.", ex);
                }
            }));
        }

        base.OnClosing(e);
    }

    private void OnDeactivatedCore()
    {
        if (_keepBehind && !_allowClose)
        {
            SendToBack();
        }
    }

    private void OnWindowStateChanged()
    {
        try
        {
            if (_allowClose)
            {
                return;
            }

            if (WindowState == WindowState.Minimized)
            {
                // A minimized window is not redrawn, so viewers would see a frozen picture: undo it.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_allowClose)
                        {
                            return;
                        }

                        WindowState = WindowState.Normal;
                        if (_keepBehind)
                        {
                            SendToBack();
                        }

                        MinimizedByUser?.Invoke(this, EventArgs.Empty);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Restoring the minimized Share Window failed.", ex);
                    }
                }));
            }
            else if (WindowState == WindowState.Normal)
            {
                Dispatcher.BeginInvoke(new Action(ApplyClientSize));
            }

            UpdateSelfView();
        }
        catch (Exception ex)
        {
            Log.Error("Handling a Share Window state change failed.", ex);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // Windows resized the window for the new scaling, but viewers should keep getting the
        // same number of pixels. While the window is being dragged this waits until the drag ends.
        if (!_inSizeMove)
        {
            Dispatcher.BeginInvoke(new Action(ApplyClientSize));
        }
    }

    /// <summary>Listens to a few raw window messages to tell "the user resized the window" from "it was only moved".</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        try
        {
            switch (msg)
            {
                case CaptureNative.WM_ENTERSIZEMOVE:
                    _inSizeMove = true;
                    _userSized = false;
                    break;

                case CaptureNative.WM_SIZING:
                    _userSized = true;
                    break;

                case CaptureNative.WM_EXITSIZEMOVE:
                    _inSizeMove = false;
                    bool sized = _userSized;
                    _userSized = false;
                    Dispatcher.BeginInvoke(new Action(() => OnSizeMoveEnded(sized)));
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("A Share Window message could not be handled.", ex);
        }

        return IntPtr.Zero;
    }

    private void OnSizeMoveEnded(bool sizedByUser)
    {
        try
        {
            if (_allowClose || _hwnd == IntPtr.Zero || WindowState != WindowState.Normal)
            {
                return;
            }

            if (sizedByUser)
            {
                if (CaptureNative.GetClientRect(_hwnd, out NativeMethods.RECT client))
                {
                    int width = client.Right - client.Left;
                    int height = client.Bottom - client.Top;
                    if (width > 0 && height > 0 && (width != _clientWidth || height != _clientHeight))
                    {
                        _clientWidth = width;
                        _clientHeight = height;
                        ClientSizeChosen?.Invoke(width, height);
                    }
                }
            }
            else
            {
                // Only moved (maybe onto a monitor with different scaling): keep the pixel size.
                ApplyClientSize();
            }

            UpdateSelfView();
        }
        catch (Exception ex)
        {
            Log.Error("Finishing a Share Window move or resize failed.", ex);
        }
    }

    // ------------------------------------------------------------------ the mirrored picture

    /// <summary>Which monitor the picture shows (needed to find this window inside the picture).</summary>
    public void SetMonitor(MonitorInfo? monitor)
    {
        _monitor = monitor;
        UpdateStageSize();
        UpdateSelfView();
    }

    /// <summary>The live picture from the capture service (null = nothing to show, the window is black).</summary>
    public void SetLiveSource(ImageSource? source)
    {
        _liveSource = source;
        UpdateStageSize();
        ApplyPictureSource();
    }

    private void ApplyPictureSource()
    {
        ImageSource? shown = _showingFrozen && _activationFrame is not null ? _activationFrame : _liveSource;
        MirrorImage.Source = shown;
        BlurMaskImage.Source = BlurMaskLayer.Visibility == Visibility.Visible ? shown : null;
    }

    /// <summary>The stage always has the pixel size of the mirrored picture, so monitor coordinates fit directly.</summary>
    private void UpdateStageSize()
    {
        int width = _stageWidth;
        int height = _stageHeight;

        if (_liveSource is BitmapSource bitmap && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
        {
            width = bitmap.PixelWidth;
            height = bitmap.PixelHeight;
        }
        else if (_monitor is not null && _monitor.Width > 0 && _monitor.Height > 0)
        {
            width = _monitor.Width;
            height = _monitor.Height;
        }

        if (width == _stageWidth && height == _stageHeight && Stage.Width == width && Stage.Height == height)
        {
            return;
        }

        _stageWidth = width;
        _stageHeight = height;
        Stage.Width = width;
        Stage.Height = height;

        // Everything that was laid out for the old size is laid out again.
        LayoutMasks();
        _visibleParts = new List<NativeMethods.RECT>();
        PlaceholderLayer.Children.Clear();
        UpdateSelfView();
    }

    // ------------------------------------------------------------------ the cover (curtain on)

    /// <summary>
    /// Applies the curtain state to the picture, immediately: when this returns, the next thing
    /// drawn is already covered. Solid / Image: the cover hides the picture. Blur: the live
    /// picture is blurred. Freeze: the picture from the moment the curtain dropped stays.
    /// Returns true while the frozen picture is shown (the capture can pause meanwhile).
    /// </summary>
    public bool ApplyCover(bool curtainOn, CoverType type, double blurRadiusAt1080)
    {
        if (curtainOn && !_curtainOn)
        {
            // The curtain drops right now: keep a copy of what viewers saw last. The Freeze cover
            // shows this copy, also when the cover type is switched to Freeze later on.
            _activationFrame = CopyCurrentPicture();
        }
        else if (!curtainOn)
        {
            _activationFrame = null;
        }

        _curtainOn = curtainOn;

        bool freeze = curtainOn && type == CoverType.Freeze && _activationFrame is not null;
        bool blur = curtainOn && type == CoverType.Blur;
        bool hideEverything = curtainOn && !freeze && !blur; // Solid, Image, or Freeze without a picture

        // The full cover first: this is what protects in the common case.
        Cover.MessageOnly = !hideEverything;
        Cover.Visibility = curtainOn ? Visibility.Visible : Visibility.Collapsed;

        _showingFrozen = freeze;
        ApplyPictureSource();

        if (blur)
        {
            double radius = Math.Max(1.0, blurRadiusAt1080 * _stageHeight / CoverViewModel.ReferenceHeight);
            _coverBlur.Radius = radius;
            MirrorGroup.Effect = _coverBlur;

            // A blur fades out at the edges of the picture; enlarging it slightly pushes that
            // faded border outside the visible area.
            _blurScale.ScaleX = 1.0 + (2.0 * radius / Math.Max(1, _stageWidth));
            _blurScale.ScaleY = 1.0 + (2.0 * radius / Math.Max(1, _stageHeight));
        }
        else
        {
            MirrorGroup.Effect = null;
            _blurScale.ScaleX = 1.0;
            _blurScale.ScaleY = 1.0;
        }

        return freeze;
    }

    /// <summary>Last resort when applying the cover failed: show nothing at all rather than the real screen.</summary>
    public void BlackOut()
    {
        try
        {
            _liveSource = null;
            _activationFrame = null;
            _showingFrozen = false;
            MirrorImage.Source = null;
            BlurMaskImage.Source = null;
        }
        catch (Exception ex)
        {
            Log.Error("Blacking out the Share Window failed.", ex);
        }
    }

    private BitmapSource? CopyCurrentPicture()
    {
        try
        {
            if (_liveSource is BitmapSource live && live.PixelWidth > 0 && live.PixelHeight > 0)
            {
                var copy = new WriteableBitmap(live);
                copy.Freeze();
                return copy;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not keep the last picture for the Freeze cover; the solid color is used.", ex);
        }

        return null;
    }

    // ------------------------------------------------------------------ masks

    /// <summary>One mask as fractions (0..1) of the picture.</summary>
    private readonly record struct MaskSpec(double X, double Y, double Width, double Height, MaskStyle Style, ImageSource? Picture);

    /// <summary>Forgets all masks. Call <see cref="LayoutMasks"/> afterwards to redraw.</summary>
    public void ClearMasks()
    {
        _masks.Clear();
    }

    /// <summary>Adds a mask (fractions of the picture). Call <see cref="LayoutMasks"/> after the last one.</summary>
    public void AddMask(double x, double y, double width, double height, MaskStyle style, ImageSource? picture)
    {
        _masks.Add(new MaskSpec(x, y, width, height, style, picture));
    }

    /// <summary>Draws the masks that were added over the picture.</summary>
    public void LayoutMasks()
    {
        try
        {
            MaskLayer.Children.Clear();
            GeometryGroup? blurRegions = null;

            foreach (MaskSpec mask in _masks)
            {
                double left = Math.Floor(Math.Clamp(mask.X, 0, 1) * _stageWidth);
                double top = Math.Floor(Math.Clamp(mask.Y, 0, 1) * _stageHeight);
                double right = Math.Ceiling(Math.Clamp(mask.X + mask.Width, 0, 1) * _stageWidth);
                double bottom = Math.Ceiling(Math.Clamp(mask.Y + mask.Height, 0, 1) * _stageHeight);
                double width = Math.Max(1, right - left);
                double height = Math.Max(1, bottom - top);

                if (mask.Style == MaskStyle.Blur)
                {
                    blurRegions ??= new GeometryGroup { FillRule = FillRule.Nonzero };
                    blurRegions.Children.Add(new RectangleGeometry(new Rect(left, top, width, height)));
                    continue;
                }

                FrameworkElement element;
                if (mask.Style == MaskStyle.Image && mask.Picture is not null)
                {
                    element = new Image { Source = mask.Picture, Stretch = Stretch.Fill };
                }
                else
                {
                    element = new Rectangle { Fill = Brushes.Black };
                }

                element.Width = width;
                element.Height = height;
                Canvas.SetLeft(element, left);
                Canvas.SetTop(element, top);
                MaskLayer.Children.Add(element);
            }

            if (blurRegions is not null)
            {
                // One blurred copy of the whole picture, visible only inside the mask rectangles.
                // The dark backing underneath makes sure nothing sharp shows through where the
                // blur thins out at the picture's edge.
                blurRegions.Freeze();
                BlurMaskBacking.Width = _stageWidth;
                BlurMaskBacking.Height = _stageHeight;
                BlurMaskImage.Width = _stageWidth;
                BlurMaskImage.Height = _stageHeight;
                _maskBlur.Radius = Math.Max(4.0, 30.0 * _stageHeight / CoverViewModel.ReferenceHeight);
                BlurMaskLayer.Clip = blurRegions;
                BlurMaskLayer.Visibility = Visibility.Visible;
            }
            else
            {
                BlurMaskLayer.Visibility = Visibility.Collapsed;
                BlurMaskLayer.Clip = null;
            }

            ApplyPictureSource();
        }
        catch (Exception ex)
        {
            Log.Error("Drawing the masks in the Share Window failed.", ex);
        }
    }

    // ------------------------------------------------------------------ "mirror in a mirror" protection

    /// <summary>
    /// Works out which parts of this window can currently be seen on the mirrored monitor and
    /// paints a grey placeholder over exactly those parts of the picture. Without this, the
    /// window would show itself showing itself (an endless tunnel). The window is NOT hidden
    /// from screen capture, because then Discord / Meet could not see it either.
    /// </summary>
    private void UpdateSelfView()
    {
        try
        {
            if (_allowClose || _showingFrozen)
            {
                return; // a frozen picture keeps the placeholders it had
            }

            List<NativeMethods.RECT> parts = ComputeVisibleParts();
            if (SameRectangles(parts, _visibleParts))
            {
                return;
            }

            _visibleParts = parts;
            DrawPlaceholders(parts);
        }
        catch (Exception ex)
        {
            Log.Error("Checking where the Share Window is visible failed.", ex);
        }
    }

    private List<NativeMethods.RECT> ComputeVisibleParts()
    {
        var parts = new List<NativeMethods.RECT>();
        MonitorInfo? monitor = _monitor;

        if (monitor is null || _hwnd == IntPtr.Zero || !IsVisible || WindowState == WindowState.Minimized)
        {
            return parts;
        }

        if (!TryGetVisibleBounds(_hwnd, out NativeMethods.RECT own))
        {
            return parts;
        }

        var monitorRect = new NativeMethods.RECT
        {
            Left = monitor.X,
            Top = monitor.Y,
            Right = monitor.X + monitor.Width,
            Bottom = monitor.Y + monitor.Height
        };

        if (!Intersect(own, monitorRect, out NativeMethods.RECT start))
        {
            return parts; // the window is on another monitor: nothing to hide
        }

        parts.Add(start);

        // Walk through the windows in front of this one and cut away what they cover.
        IntPtr current = _hwnd;
        for (int i = 0; i < 1500 && parts.Count > 0 && parts.Count < 200; i++)
        {
            current = CaptureNative.GetWindow(current, CaptureNative.GW_HWNDPREV);
            if (current == IntPtr.Zero)
            {
                break;
            }

            if (!CaptureNative.IsWindowVisible(current) || CaptureNative.IsIconic(current))
            {
                continue;
            }

            // Click-through and see-through helper windows (overlays, shadows) do not really hide anything.
            long exStyle = NativeMethods.GetWindowStyleEx(current);
            if ((exStyle & CaptureNative.WS_EX_TRANSPARENT) != 0)
            {
                continue;
            }
            if ((exStyle & CaptureNative.WS_EX_LAYERED) != 0 && (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            {
                continue;
            }

            // "Cloaked" = exists but is not shown (other virtual desktop, sleeping store app).
            if (CaptureNative.DwmGetWindowAttributeInt(current, CaptureNative.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                continue;
            }

            if (!TryGetVisibleBounds(current, out NativeMethods.RECT other))
            {
                continue;
            }

            parts = Subtract(parts, other);
        }

        return parts;
    }

    /// <summary>The window rectangle without the invisible resize border Windows adds around it.</summary>
    private static bool TryGetVisibleBounds(IntPtr hwnd, out NativeMethods.RECT rect)
    {
        if (CaptureNative.DwmGetWindowAttributeRect(hwnd, CaptureNative.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, 16) == 0 &&
            rect.Right > rect.Left && rect.Bottom > rect.Top)
        {
            return true;
        }

        return NativeMethods.GetWindowRect(hwnd, out rect) && rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    private static bool Intersect(NativeMethods.RECT a, NativeMethods.RECT b, out NativeMethods.RECT result)
    {
        result = new NativeMethods.RECT
        {
            Left = Math.Max(a.Left, b.Left),
            Top = Math.Max(a.Top, b.Top),
            Right = Math.Min(a.Right, b.Right),
            Bottom = Math.Min(a.Bottom, b.Bottom)
        };

        return result.Right > result.Left && result.Bottom > result.Top;
    }

    /// <summary>Removes <paramref name="cut"/> from every rectangle; what is left of each becomes up to four smaller ones.</summary>
    private static List<NativeMethods.RECT> Subtract(List<NativeMethods.RECT> parts, NativeMethods.RECT cut)
    {
        var result = new List<NativeMethods.RECT>(parts.Count + 3);

        foreach (NativeMethods.RECT part in parts)
        {
            if (!Intersect(part, cut, out NativeMethods.RECT overlap))
            {
                result.Add(part);
                continue;
            }

            if (overlap.Top > part.Top)
            {
                result.Add(new NativeMethods.RECT { Left = part.Left, Top = part.Top, Right = part.Right, Bottom = overlap.Top });
            }
            if (overlap.Bottom < part.Bottom)
            {
                result.Add(new NativeMethods.RECT { Left = part.Left, Top = overlap.Bottom, Right = part.Right, Bottom = part.Bottom });
            }
            if (overlap.Left > part.Left)
            {
                result.Add(new NativeMethods.RECT { Left = part.Left, Top = overlap.Top, Right = overlap.Left, Bottom = overlap.Bottom });
            }
            if (overlap.Right < part.Right)
            {
                result.Add(new NativeMethods.RECT { Left = overlap.Right, Top = overlap.Top, Right = part.Right, Bottom = overlap.Bottom });
            }
        }

        return result;
    }

    private static bool SameRectangles(List<NativeMethods.RECT> a, List<NativeMethods.RECT> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Left != b[i].Left || a[i].Top != b[i].Top || a[i].Right != b[i].Right || a[i].Bottom != b[i].Bottom)
            {
                return false;
            }
        }

        return true;
    }

    private void DrawPlaceholders(List<NativeMethods.RECT> parts)
    {
        PlaceholderLayer.Children.Clear();

        MonitorInfo? monitor = _monitor;
        if (monitor is null || monitor.Width <= 0 || monitor.Height <= 0)
        {
            return;
        }

        // Monitor pixels -> stage units (normally 1:1).
        double scaleX = (double)_stageWidth / monitor.Width;
        double scaleY = (double)_stageHeight / monitor.Height;
        double fontSize = Math.Max(10.0, 18.0 * _stageHeight / CoverViewModel.ReferenceHeight);

        foreach (NativeMethods.RECT part in parts)
        {
            double width = (part.Right - part.Left) * scaleX;
            double height = (part.Bottom - part.Top) * scaleY;

            var box = new Border
            {
                Width = width,
                Height = height,
                Background = PlaceholderBrush,
                BorderBrush = PlaceholderBorderBrush,
                BorderThickness = new Thickness(Math.Max(1.0, fontSize / 12.0))
            };

            // The label only where there is room for it.
            if (width >= fontSize * 9 && height >= fontSize * 2.5)
            {
                box.Child = new TextBlock
                {
                    Text = "Share Window",
                    FontSize = fontSize,
                    Foreground = PlaceholderTextBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            Canvas.SetLeft(box, (part.Left - monitor.X) * scaleX);
            Canvas.SetTop(box, (part.Top - monitor.Y) * scaleY);
            PlaceholderLayer.Children.Add(box);
        }
    }

    private static Brush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
