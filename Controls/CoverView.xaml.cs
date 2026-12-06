using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using ScreenCurtain.Models;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels;

namespace ScreenCurtain.Controls;

/// <summary>
/// Draws the current cover (color, image, blurred or frozen picture of the screen, text message)
/// into whatever space it is given. Used by the Mode 1 curtain, the Share Window and the previews,
/// so they all look the same. Sizes (font, blur) are relative to a 1080-pixel-high screen, which
/// keeps small previews proportional to the real thing.
/// </summary>
public partial class CoverView : UserControl
{
    /// <summary>
    /// The picture of the screen used by the Blur and Freeze covers. Without it, those
    /// cover types show the solid color (the screen stays hidden either way).
    /// </summary>
    public static readonly DependencyProperty SnapshotProperty = DependencyProperty.Register(
        nameof(Snapshot), typeof(ImageSource), typeof(CoverView),
        new PropertyMetadata(null, OnVisualPropertyChanged));

    /// <summary>
    /// True = draw only the text message on a see-through background. Used by the Share Window
    /// for Blur and Freeze, where the mirrored picture itself is blurred or frozen underneath.
    /// </summary>
    public static readonly DependencyProperty MessageOnlyProperty = DependencyProperty.Register(
        nameof(MessageOnly), typeof(bool), typeof(CoverView),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    private readonly CoverViewModel? _viewModel;
    private readonly BlurEffect _blur = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
    private readonly DropShadowEffect _shadow = new() { ShadowDepth = 0, Opacity = 0.85 };

    public CoverView()
    {
        InitializeComponent();

        try
        {
            _viewModel = CoverViewModel.Get(App.Services);

            // A weak subscription: the shared model lives as long as the app, the views come and go.
            WeakEventManager<CoverViewModel, EventArgs>.AddHandler(_viewModel, nameof(CoverViewModel.Changed), OnCoverChanged);
        }
        catch (Exception ex)
        {
            // Without the model the control stays plain black, which is still a cover.
            Log.Error("A cover view could not connect to the cover settings.", ex);
        }

        SizeChanged += OnSizeChanged;
        Refresh();
    }

    public ImageSource? Snapshot
    {
        get => (ImageSource?)GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
    }

    public bool MessageOnly
    {
        get => (bool)GetValue(MessageOnlyProperty);
        set => SetValue(MessageOnlyProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CoverView view)
        {
            view.Refresh();
        }
    }

    private void OnCoverChanged(object? sender, EventArgs e) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Refresh();

    /// <summary>Applies the cover settings to the layers. Never throws: a failed layer leaves the solid color.</summary>
    private void Refresh()
    {
        try
        {
            ApplyLayers();
        }
        catch (Exception ex)
        {
            Log.Error("Drawing the cover failed; the plain color is shown.", ex);
            try
            {
                if (!MessageOnly)
                {
                    SolidLayer.Visibility = Visibility.Visible;
                }
                ImageLayer.Visibility = Visibility.Collapsed;
                SnapshotImage.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                // Nothing more can be done here.
            }
        }
    }

    private void ApplyLayers()
    {
        CoverViewModel? vm = _viewModel;
        if (vm is null)
        {
            return;
        }

        double width = ActualWidth;
        double height = ActualHeight;
        if (height <= 0 && !double.IsNaN(Height))
        {
            height = Height;
        }
        if (width <= 0 && !double.IsNaN(Width))
        {
            width = Width;
        }

        double scale = height > 0 ? height / CoverViewModel.ReferenceHeight : 1.0;
        bool messageOnly = MessageOnly;
        CoverType type = vm.Type;

        // ----- 1. solid color -----
        SolidLayer.Background = vm.SolidBrush;
        SolidLayer.Visibility = messageOnly ? Visibility.Collapsed : Visibility.Visible;

        // ----- 2. image -----
        BitmapSource? image = vm.Image;
        if (!messageOnly && type == CoverType.Image && image is not null)
        {
            ImageLayer.Background = CreateImageBrush(image, vm.ImageFit, width, height, scale);
            ImageLayer.Visibility = Visibility.Visible;
        }
        else
        {
            ImageLayer.Visibility = Visibility.Collapsed;
            ImageLayer.Background = null;
        }

        // ----- 3. picture of the screen (blurred or as it is) -----
        ImageSource? snapshot = Snapshot;
        if (!messageOnly && snapshot is not null && (type == CoverType.Blur || type == CoverType.Freeze))
        {
            SnapshotImage.Source = snapshot;
            if (type == CoverType.Blur)
            {
                double radius = Math.Max(0.5, vm.BlurRadius * scale);
                _blur.Radius = radius;
                SnapshotImage.Effect = _blur;

                // A blur fades out towards the edges of the picture. Making the picture a little
                // larger than the cover pushes that faded border outside, where it is cut off.
                SnapshotImage.Margin = new Thickness(-radius);
            }
            else
            {
                SnapshotImage.Effect = null;
                SnapshotImage.Margin = new Thickness(0);
            }
            SnapshotImage.Visibility = Visibility.Visible;
        }
        else
        {
            SnapshotImage.Visibility = Visibility.Collapsed;
            SnapshotImage.Effect = null;
            SnapshotImage.Source = null;
            SnapshotImage.Margin = new Thickness(0);
        }

        // ----- 4. message -----
        if (vm.MessageVisible)
        {
            double fontSize = Math.Max(1.0, vm.MessageFontSize * scale);
            MessageBlock.Text = vm.MessageText;
            MessageBlock.FontSize = fontSize;
            MessageBlock.Foreground = vm.MessageBrush;
            MessageBlock.HorizontalAlignment = vm.MessageHorizontalAlignment;
            MessageBlock.VerticalAlignment = vm.MessageVerticalAlignment;
            MessageBlock.TextAlignment = vm.MessageTextAlignment;
            MessageBlock.Margin = new Thickness(Math.Max(2.0, 48.0 * scale));

            _shadow.Color = vm.MessageShadowColor;
            _shadow.BlurRadius = Math.Max(2.0, fontSize * 0.18);
            MessageBlock.Effect = _shadow;
            MessageBlock.Visibility = Visibility.Visible;
        }
        else
        {
            MessageBlock.Visibility = Visibility.Collapsed;
            MessageBlock.Effect = null;
            MessageBlock.Text = "";
        }
    }

    private static Brush CreateImageBrush(BitmapSource image, ImageFit fit, double width, double height, double scale)
    {
        var brush = new ImageBrush(image)
        {
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center,
            TileMode = TileMode.None
        };

        switch (fit)
        {
            case ImageFit.Fit:
                brush.Stretch = Stretch.Uniform;
                break;

            case ImageFit.Center:
                // Original size, not stretched: one image pixel is one pixel of a 1080p screen.
                // The size is given explicitly so that small previews stay proportional.
                double imageWidth = image.PixelWidth * scale;
                double imageHeight = image.PixelHeight * scale;
                if (width > 0 && height > 0 && imageWidth > 0 && imageHeight > 0)
                {
                    brush.Stretch = Stretch.Fill;
                    brush.ViewportUnits = BrushMappingMode.Absolute;
                    brush.Viewport = new Rect((width - imageWidth) / 2.0, (height - imageHeight) / 2.0, imageWidth, imageHeight);
                }
                else
                {
                    brush.Stretch = Stretch.None;
                }
                break;

            default:
                brush.Stretch = Stretch.UniformToFill;
                break;
        }

        brush.Freeze();
        return brush;
    }
}
