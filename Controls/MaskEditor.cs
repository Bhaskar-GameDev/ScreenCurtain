using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenCurtain.Models;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain.Controls;

/// <summary>
/// The drawing area of the Masks page: a screenshot of one monitor with the masks drawn on top.
///
/// Mouse:  drag on the empty picture = draw a new mask, drag inside a mask = move it,
///         drag a corner square of the selected mask = resize it, click = select.
/// Keys:   Delete removes the selected mask, Escape cancels a drag.
///
/// Two kinds of coordinates are used:
///   "fractions": 0..1 of the monitor (0,0 = top left, 1,1 = bottom right). Masks are saved this way.
///   "pixels":    positions inside this control (WPF units), used for the mouse and for drawing.
/// GetPictureRect() says where the picture sits inside the control; ToFraction() and ToPixels()
/// convert between the two.
/// </summary>
public sealed class MaskEditor : FrameworkElement
{
    // ------------------------------------------------------------------ properties set from XAML

    /// <summary>The screenshot to draw on, or null (a grey area with a hint is shown then).</summary>
    public static readonly DependencyProperty SnapshotProperty = DependencyProperty.Register(
        nameof(Snapshot), typeof(ImageSource), typeof(MaskEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The masks to show (a list of MaskItemViewModel).</summary>
    public static readonly DependencyProperty MasksProperty = DependencyProperty.Register(
        nameof(Masks), typeof(IEnumerable), typeof(MaskEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The selected mask (two-way: the editor changes it when the user clicks).</summary>
    public static readonly DependencyProperty SelectedMaskProperty = DependencyProperty.Register(
        nameof(SelectedMask), typeof(MaskItemViewModel), typeof(MaskEditor),
        new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>Any change of this number makes the editor draw itself again (the page counts it up).</summary>
    public static readonly DependencyProperty RevisionProperty = DependencyProperty.Register(
        nameof(Revision), typeof(int), typeof(MaskEditor),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Width divided by height of the monitor; the picture keeps this shape.</summary>
    public static readonly DependencyProperty AspectRatioProperty = DependencyProperty.Register(
        nameof(AspectRatio), typeof(double), typeof(MaskEditor),
        new FrameworkPropertyMetadata(DefaultAspect,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Run when a new rectangle was drawn. The parameter is a Rect in fractions.</summary>
    public static readonly DependencyProperty CreateCommandProperty = DependencyProperty.Register(
        nameof(CreateCommand), typeof(ICommand), typeof(MaskEditor), new FrameworkPropertyMetadata(null));

    /// <summary>Run when the Delete key is pressed.</summary>
    public static readonly DependencyProperty DeleteCommandProperty = DependencyProperty.Register(
        nameof(DeleteCommand), typeof(ICommand), typeof(MaskEditor), new FrameworkPropertyMetadata(null));

    public ImageSource? Snapshot
    {
        get => (ImageSource?)GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
    }

    public IEnumerable? Masks
    {
        get => (IEnumerable?)GetValue(MasksProperty);
        set => SetValue(MasksProperty, value);
    }

    public MaskItemViewModel? SelectedMask
    {
        get => (MaskItemViewModel?)GetValue(SelectedMaskProperty);
        set => SetValue(SelectedMaskProperty, value);
    }

    public int Revision
    {
        get => (int)GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public double AspectRatio
    {
        get => (double)GetValue(AspectRatioProperty);
        set => SetValue(AspectRatioProperty, value);
    }

    public ICommand? CreateCommand
    {
        get => (ICommand?)GetValue(CreateCommandProperty);
        set => SetValue(CreateCommandProperty, value);
    }

    public ICommand? DeleteCommand
    {
        get => (ICommand?)GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    // ------------------------------------------------------------------ constants and drawing tools

    private const double DefaultAspect = 16.0 / 9.0;

    /// <summary>Size of the corner squares of the selected mask, in pixels.</summary>
    private const double HandleSize = 10;

    /// <summary>How close (in pixels) the mouse must be to a corner to grab it.</summary>
    private const double HandleReach = 9;

    /// <summary>A drawn rectangle smaller than this (in pixels) counts as a click, not as a new mask.</summary>
    private const double MinimumDrawPixels = 6;

    // Fixed colors (not theme colors): they must stay readable on top of any screenshot.
    private static readonly Brush PlaceholderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x42)));
    private static readonly Brush HintTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCB, 0xD0)));
    private static readonly Brush BlackFill = Frozen(new SolidColorBrush(Color.FromArgb(0xB4, 0x00, 0x00, 0x00)));
    private static readonly Brush BlurFill = Frozen(new SolidColorBrush(Color.FromArgb(0xB4, 0x3C, 0x50, 0x68)));
    private static readonly Brush ImageFill = Frozen(new SolidColorBrush(Color.FromArgb(0xB4, 0x58, 0x3C, 0x68)));
    private static readonly Brush DisabledFill = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0x00, 0x00, 0x00)));
    private static readonly Brush DrawFill = Frozen(new SolidColorBrush(Color.FromArgb(0x60, 0x00, 0x00, 0x00)));
    private static readonly Brush LabelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly Brush HandleFill = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly Brush FallbackAccent = Frozen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)));
    private static readonly Pen OutlinePen = FrozenPen(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), 1, dashed: false);
    private static readonly Pen DisabledPen = FrozenPen(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), 1, dashed: true);
    private static readonly Pen DrawPen = FrozenPen(Color.FromRgb(0xFF, 0xFF, 0xFF), 1.5, dashed: true);
    private static readonly Pen FramePen = FrozenPen(Color.FromArgb(0x80, 0x80, 0x80, 0x80), 1, dashed: false);
    private static readonly Pen HandlePen = FrozenPen(Color.FromRgb(0x20, 0x20, 0x20), 1, dashed: false);
    private static readonly Typeface LabelTypeface = new Typeface("Segoe UI");

    // ------------------------------------------------------------------ state of a mouse drag

    private enum DragMode
    {
        None,
        Draw,
        Move,
        Resize
    }

    private DragMode _drag = DragMode.None;
    private MaskItemViewModel? _dragItem;  // the mask being moved or resized
    private Point _dragStart;              // where the mouse went down (fractions, not limited to the picture)
    private Rect _dragOriginal;            // the mask's rectangle when the drag began (fractions)
    private Point _resizeAnchor;           // the corner that stays in place while resizing (fractions)
    private Rect _drawRect;                // the new rectangle while drawing (fractions)
    private bool _dragChanged;             // true once the mouse really moved the mask

    public MaskEditor()
    {
        Focusable = true;            // needed to receive the Delete key
        FocusVisualStyle = null;     // no dotted focus rectangle around the picture
        ClipToBounds = true;
        SnapsToDevicePixels = true;

        // The screenshot is shown much smaller than it is; this keeps small text in it readable.
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

        // Clicking gives the editor the keyboard focus, and WPF then scrolls a focused element
        // fully into view. That would move the picture under the mouse in the middle of a
        // click, so the request is swallowed here.
        RequestBringIntoView += (_, e) => e.Handled = true;
    }

    // ------------------------------------------------------------------ size and coordinate conversion

    private double GetAspect()
    {
        double aspect = AspectRatio;
        return double.IsNaN(aspect) || double.IsInfinity(aspect) || aspect < 0.1 || aspect > 10
            ? DefaultAspect
            : aspect;
    }

    /// <summary>Asks for the full available width and the height that matches the monitor's shape.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        double aspect = GetAspect();

        double width = double.IsNaN(availableSize.Width) || double.IsInfinity(availableSize.Width)
            ? 640
            : Math.Max(0, availableSize.Width);
        double height = width / aspect;

        // Not taller than allowed (MaxHeight in XAML arrives here as availableSize.Height).
        if (!double.IsNaN(availableSize.Height) && !double.IsInfinity(availableSize.Height) && height > availableSize.Height)
        {
            height = Math.Max(0, availableSize.Height);
            width = height * aspect;
        }

        return new Size(width, height);
    }

    /// <summary>
    /// Where the picture sits inside the control: as large as possible, shape kept, centered.
    /// Returns false when the control has no usable size (then nothing is drawn or clickable).
    /// </summary>
    private bool TryGetPictureRect(out Rect picture)
    {
        picture = new Rect(0, 0, 0, 0);

        double controlWidth = ActualWidth;
        double controlHeight = ActualHeight;
        if (double.IsNaN(controlWidth) || double.IsNaN(controlHeight) || controlWidth < 4 || controlHeight < 4)
        {
            return false;
        }

        double aspect = GetAspect();
        double width = controlWidth;
        double height = width / aspect;
        if (height > controlHeight)
        {
            height = controlHeight;
            width = height * aspect;
        }

        if (width < 2 || height < 2)
        {
            return false;
        }

        picture = new Rect((controlWidth - width) / 2, (controlHeight - height) / 2, width, height);
        return true;
    }

    /// <summary>Control pixels to fractions of the picture. The result may lie outside 0..1.</summary>
    private static Point ToFraction(Rect picture, Point pixel) =>
        new Point((pixel.X - picture.X) / picture.Width, (pixel.Y - picture.Y) / picture.Height);

    /// <summary>A rectangle in fractions to control pixels.</summary>
    private static Rect ToPixels(Rect picture, Rect fraction) =>
        new Rect(
            picture.X + fraction.X * picture.Width,
            picture.Y + fraction.Y * picture.Height,
            Math.Max(0, fraction.Width * picture.Width),
            Math.Max(0, fraction.Height * picture.Height));

    private static double Clamp01(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

    private static Point Clamp01(Point point) => new Point(Clamp01(point.X), Clamp01(point.Y));

    /// <summary>The masks as a plain list (never null).</summary>
    private List<MaskItemViewModel> GetMasks()
    {
        var list = new List<MaskItemViewModel>();
        IEnumerable? source = Masks;
        if (source is null)
        {
            return list;
        }

        foreach (object? entry in source)
        {
            if (entry is MaskItemViewModel mask)
            {
                list.Add(mask);
            }
        }

        return list;
    }

    // ------------------------------------------------------------------ hit testing

    /// <summary>
    /// The four corners of a rectangle in this order: 0 = top left, 1 = top right,
    /// 2 = bottom left, 3 = bottom right. The opposite corner of n is always 3 - n.
    /// </summary>
    private static Point Corner(Rect rect, int index) => index switch
    {
        0 => rect.TopLeft,
        1 => rect.TopRight,
        2 => rect.BottomLeft,
        _ => rect.BottomRight
    };

    /// <summary>Which corner square of this mask is under the mouse (0..3), or -1.</summary>
    private static int HitCorner(Rect picture, MaskItemViewModel mask, Point pixel)
    {
        Rect rect = ToPixels(picture, mask.Bounds);
        for (int i = 0; i < 4; i++)
        {
            Point corner = Corner(rect, i);
            if (Math.Abs(pixel.X - corner.X) <= HandleReach && Math.Abs(pixel.Y - corner.Y) <= HandleReach)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The mask under the mouse, or null. The selected mask wins (so it can be moved even when
    /// another mask lies over it); otherwise the one drawn last, because that one is on top.
    /// </summary>
    private static MaskItemViewModel? HitMask(Rect picture, List<MaskItemViewModel> masks, MaskItemViewModel? selected, Point pixel)
    {
        if (selected is not null && masks.Contains(selected) && ToPixels(picture, selected.Bounds).Contains(pixel))
        {
            return selected;
        }

        for (int i = masks.Count - 1; i >= 0; i--)
        {
            if (ToPixels(picture, masks[i].Bounds).Contains(pixel))
            {
                return masks[i];
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        try
        {
            Focus();

            if (_drag != DragMode.None)
            {
                if (IsMouseCaptured)
                {
                    return; // a drag is already going on
                }

                CancelDrag(); // left over from a drag that never ended properly: start clean
            }

            if (!TryGetPictureRect(out Rect picture))
            {
                return;
            }

            Point pixel = e.GetPosition(this);
            List<MaskItemViewModel> masks = GetMasks();
            MaskItemViewModel? selected = SelectedMask;

            // 1. A corner square of the selected mask: resize. The opposite corner stays where it is.
            if (selected is not null && masks.Contains(selected))
            {
                int corner = HitCorner(picture, selected, pixel);
                if (corner >= 0)
                {
                    _drag = DragMode.Resize;
                    _dragItem = selected;
                    _dragOriginal = selected.Bounds;
                    _resizeAnchor = Corner(selected.Bounds, 3 - corner);
                }
            }

            // 2. Inside a mask: select it and get ready to move it.
            if (_drag == DragMode.None)
            {
                MaskItemViewModel? hit = HitMask(picture, masks, selected, pixel);
                if (hit is not null)
                {
                    SetCurrentValue(SelectedMaskProperty, hit);
                    _drag = DragMode.Move;
                    _dragItem = hit;
                    _dragOriginal = hit.Bounds;
                }
            }

            // 3. Empty part of the picture: nothing is selected any more, start drawing a new mask.
            if (_drag == DragMode.None)
            {
                if (!picture.Contains(pixel))
                {
                    return; // the grey margin beside the picture
                }

                SetCurrentValue(SelectedMaskProperty, null);
                _drag = DragMode.Draw;
                Point start = Clamp01(ToFraction(picture, pixel));
                _drawRect = new Rect(start, start);
            }

            _dragStart = ToFraction(picture, pixel);
            _dragChanged = false;

            // Capturing the mouse keeps the drag going when the pointer leaves the control.
            if (!CaptureMouse())
            {
                CancelDrag();
                return;
            }

            e.Handled = true;
            InvalidateVisual();
        }
        catch (Exception ex)
        {
            Log.Error("Mask editor: mouse down failed.", ex);
            CancelDrag();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        try
        {
            if (!TryGetPictureRect(out Rect picture))
            {
                return;
            }

            Point pixel = e.GetPosition(this);

            if (_drag == DragMode.None)
            {
                UpdateCursor(picture, pixel);
                return;
            }

            Point now = ToFraction(picture, pixel);

            switch (_drag)
            {
                case DragMode.Draw:
                    // From where the mouse went down to where it is now, kept inside the picture.
                    _drawRect = new Rect(Clamp01(_dragStart), Clamp01(now));
                    break;

                case DragMode.Move:
                    if (_dragItem is not null)
                    {
                        // Shift by the mouse movement; SetBounds keeps the mask inside the picture.
                        _dragItem.SetBounds(
                            _dragOriginal.X + (now.X - _dragStart.X),
                            _dragOriginal.Y + (now.Y - _dragStart.Y),
                            _dragOriginal.Width,
                            _dragOriginal.Height);
                        _dragChanged = true;
                    }
                    break;

                case DragMode.Resize:
                    if (_dragItem is not null)
                    {
                        Rect resized = ResizeFromAnchor(_resizeAnchor, Clamp01(now), MinimumFraction(picture));
                        _dragItem.SetBounds(resized.X, resized.Y, resized.Width, resized.Height);
                        _dragChanged = true;
                    }
                    break;
            }

            InvalidateVisual();
        }
        catch (Exception ex)
        {
            Log.Error("Mask editor: mouse move failed.", ex);
            CancelDrag();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_drag != DragMode.None)
        {
            FinishDrag(createDrawnMask: true);
            e.Handled = true;
        }
    }

    /// <summary>The drag was interrupted from outside (for example by Alt+Tab): keep what was moved, drop a half-drawn mask.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);

        if (_drag != DragMode.None)
        {
            FinishDrag(createDrawnMask: false);
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);

        if (_drag == DragMode.None)
        {
            Cursor = null;
        }
    }

    /// <summary>
    /// Smallest mask size as fractions (X = width, Y = height): at least 8 pixels in the editor
    /// so a mask can always be grabbed again, and never below the limit of the settings file.
    /// </summary>
    private static Point MinimumFraction(Rect picture) =>
        new Point(
            Math.Min(1, Math.Max(MaskItemViewModel.MinimumSize, 8 / picture.Width)),
            Math.Min(1, Math.Max(MaskItemViewModel.MinimumSize, 8 / picture.Height)));

    /// <summary>
    /// The rectangle between the fixed corner and the mouse (both in fractions, inside 0..1).
    /// If it would get smaller than the minimum it grows away from the fixed corner again.
    /// </summary>
    private static Rect ResizeFromAnchor(Point anchor, Point mouse, Point minimum)
    {
        double left = Math.Min(anchor.X, mouse.X);
        double right = Math.Max(anchor.X, mouse.X);
        double top = Math.Min(anchor.Y, mouse.Y);
        double bottom = Math.Max(anchor.Y, mouse.Y);

        if (right - left < minimum.X)
        {
            if (mouse.X >= anchor.X) right = left + minimum.X; else left = right - minimum.X;
        }

        if (bottom - top < minimum.Y)
        {
            if (mouse.Y >= anchor.Y) bottom = top + minimum.Y; else top = bottom - minimum.Y;
        }

        // Growing to the minimum size may have pushed the rectangle over an edge: slide it back in.
        if (left < 0) { right -= left; left = 0; }
        if (right > 1) { left -= right - 1; right = 1; }
        if (top < 0) { bottom -= top; top = 0; }
        if (bottom > 1) { top -= bottom - 1; bottom = 1; }

        left = Clamp01(left);
        top = Clamp01(top);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    /// <summary>Ends a drag: saves a moved or resized mask, or creates the newly drawn one.</summary>
    private void FinishDrag(bool createDrawnMask)
    {
        DragMode mode = _drag;
        MaskItemViewModel? item = _dragItem;
        Rect drawn = _drawRect;
        bool changed = _dragChanged;

        // Reset first: releasing the mouse below raises LostMouseCapture, which must find "no drag".
        _drag = DragMode.None;
        _dragItem = null;
        _dragChanged = false;

        try
        {
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }

            if ((mode == DragMode.Move || mode == DragMode.Resize) && item is not null && changed)
            {
                // Saved once, when the drag ends, not on every mouse move.
                item.CommitBounds();
            }
            else if (mode == DragMode.Draw && createDrawnMask && TryGetPictureRect(out Rect picture))
            {
                bool bigEnough =
                    drawn.Width * picture.Width >= MinimumDrawPixels &&
                    drawn.Height * picture.Height >= MinimumDrawPixels;

                ICommand? create = CreateCommand;
                if (bigEnough && create is not null && create.CanExecute(drawn))
                {
                    create.Execute(drawn);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Mask editor: could not finish the mouse drag.", ex);
        }

        InvalidateVisual();
    }

    /// <summary>Stops a drag and puts a moved or resized mask back where it was.</summary>
    private void CancelDrag()
    {
        DragMode mode = _drag;
        MaskItemViewModel? item = _dragItem;
        Rect original = _dragOriginal;

        _drag = DragMode.None;
        _dragItem = null;
        _dragChanged = false;

        try
        {
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }

            if ((mode == DragMode.Move || mode == DragMode.Resize) && item is not null)
            {
                item.SetBounds(original.X, original.Y, original.Width, original.Height);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Mask editor: could not cancel the mouse drag.", ex);
        }

        InvalidateVisual();
    }

    /// <summary>Shows by the mouse pointer what a drag would do at this spot.</summary>
    private void UpdateCursor(Rect picture, Point pixel)
    {
        List<MaskItemViewModel> masks = GetMasks();
        MaskItemViewModel? selected = SelectedMask;

        if (selected is not null && masks.Contains(selected))
        {
            int corner = HitCorner(picture, selected, pixel);
            if (corner == 0 || corner == 3)
            {
                Cursor = Cursors.SizeNWSE;
                return;
            }

            if (corner == 1 || corner == 2)
            {
                Cursor = Cursors.SizeNESW;
                return;
            }
        }

        if (HitMask(picture, masks, selected, pixel) is not null)
        {
            Cursor = Cursors.SizeAll;
        }
        else if (picture.Contains(pixel))
        {
            Cursor = Cursors.Cross;
        }
        else
        {
            Cursor = null;
        }
    }

    // ------------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        try
        {
            if (e.Key == Key.Escape && _drag != DragMode.None)
            {
                CancelDrag();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && _drag == DragMode.None)
            {
                ICommand? delete = DeleteCommand;
                if (delete is not null && delete.CanExecute(null))
                {
                    delete.Execute(null);
                }

                e.Handled = true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Mask editor: key press failed.", ex);
        }
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        try
        {
            double controlWidth = ActualWidth;
            double controlHeight = ActualHeight;
            if (double.IsNaN(controlWidth) || double.IsNaN(controlHeight) || controlWidth <= 0 || controlHeight <= 0)
            {
                return;
            }

            // An invisible background over the whole control, so the mouse is noticed everywhere.
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, controlWidth, controlHeight));

            if (!TryGetPictureRect(out Rect picture))
            {
                return;
            }

            // 1. The screenshot, or a grey placeholder with a hint.
            ImageSource? snapshot = Snapshot;
            if (snapshot is not null)
            {
                drawingContext.DrawImage(snapshot, picture);
            }
            else
            {
                drawingContext.DrawRectangle(PlaceholderBrush, null, picture);
                DrawCenteredText(drawingContext, picture, "No screenshot yet. Press \"Take screenshot\".", HintTextBrush, 14);
            }

            // 2. The masks, in list order (the last one ends up on top).
            MaskItemViewModel? selected = SelectedMask;
            foreach (MaskItemViewModel mask in GetMasks())
            {
                Rect rect = ToPixels(picture, mask.Bounds);
                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    continue;
                }

                Brush fill = !mask.Enabled ? DisabledFill
                    : mask.Style == MaskStyle.Blur ? BlurFill
                    : mask.Style == MaskStyle.Image ? ImageFill
                    : BlackFill;

                drawingContext.DrawRectangle(fill, mask.Enabled ? OutlinePen : DisabledPen, rect);
                DrawCenteredText(drawingContext, rect, mask.Enabled ? mask.StyleName : mask.StyleName + " (off)", LabelBrush, 12);
            }

            // 3. The selected mask: a thicker colored frame and a small square on each corner.
            if (selected is not null && GetMasks().Contains(selected))
            {
                Rect rect = ToPixels(picture, selected.Bounds);
                Brush accent = TryFindResource("Brush.Accent") as Brush ?? FallbackAccent;
                drawingContext.DrawRectangle(null, new Pen(accent, 2), rect);

                for (int i = 0; i < 4; i++)
                {
                    Point corner = Corner(rect, i);
                    drawingContext.DrawRectangle(HandleFill, HandlePen,
                        new Rect(corner.X - HandleSize / 2, corner.Y - HandleSize / 2, HandleSize, HandleSize));
                }
            }

            // 4. The rectangle that is being drawn right now.
            if (_drag == DragMode.Draw)
            {
                Rect rect = ToPixels(picture, _drawRect);
                if (rect.Width > 0 && rect.Height > 0)
                {
                    drawingContext.DrawRectangle(DrawFill, DrawPen, rect);
                }
            }

            // 5. A thin frame around the picture.
            drawingContext.DrawRectangle(null, FramePen, picture);
        }
        catch (Exception ex)
        {
            Log.Error("Mask editor: drawing failed.", ex);
        }
    }

    /// <summary>Writes one line of text in the middle of a rectangle, but only if it fits.</summary>
    private void DrawCenteredText(DrawingContext drawingContext, Rect area, string text, Brush brush, double fontSize)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            fontSize,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        if (formatted.Width + 8 > area.Width || formatted.Height + 4 > area.Height)
        {
            return;
        }

        drawingContext.DrawText(formatted, new Point(
            area.X + (area.Width - formatted.Width) / 2,
            area.Y + (area.Height - formatted.Height) / 2));
    }

    // ------------------------------------------------------------------ helpers for the fixed brushes and pens

    private static Brush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness, bool dashed)
    {
        var pen = new Pen(Frozen(new SolidColorBrush(color)), thickness);
        if (dashed)
        {
            pen.DashStyle = DashStyles.Dash;
        }

        pen.Freeze();
        return pen;
    }
}
