using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels;

/// <summary>
/// What a cover looks like right now: color, image, blur strength and the text message.
/// One shared instance (get it with <see cref="Get"/>) feeds every place that draws a cover:
/// the Mode 1 curtain, the Share Window and the previews. It re-reads the settings by itself
/// whenever the Cover settings change, so all of them update together and immediately.
/// </summary>
public sealed class CoverViewModel : ObservableObject
{
    /// <summary>Font sizes, blur and "Center" images are defined for a screen this many pixels high.</summary>
    public const double ReferenceHeight = 1080.0;

    private readonly AppServices _services;

    private CoverType _type = CoverType.Solid;
    private Brush _solidBrush = Brushes.Black;
    private BitmapSource? _image;
    private ImageFit _imageFit = ImageFit.Fill;
    private double _blurRadius = 20;
    private bool _messageVisible;
    private string _messageText = "";
    private double _messageFontSize = 48;
    private Brush _messageBrush = Brushes.White;
    private Color _messageShadowColor = Colors.Black;
    private HorizontalAlignment _messageHorizontalAlignment = HorizontalAlignment.Center;
    private VerticalAlignment _messageVerticalAlignment = VerticalAlignment.Center;
    private TextAlignment _messageTextAlignment = TextAlignment.Center;

    // What the user was last told, so the same problem is not reported again and again.
    private string? _lastImageWarningKey;
    private string? _lastColorWarning;

    public CoverViewModel(AppServices services)
    {
        _services = services;

        try
        {
            _services.Settings.Changed += OnSettingsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("The cover could not listen for settings changes.", ex);
        }

        Reload();
    }

    /// <summary>The one shared instance.</summary>
    public static CoverViewModel Get(AppServices services) =>
        services.GetOrCreate(() => new CoverViewModel(services));

    /// <summary>Raised once after any of the values below changed (after a settings change).</summary>
    public event EventHandler? Changed;

    public CoverType Type
    {
        get => _type;
        private set => SetProperty(ref _type, value);
    }

    /// <summary>True for Blur and Freeze: these need a picture of the screen.</summary>
    public bool UsesSnapshot => _type is CoverType.Blur or CoverType.Freeze;

    /// <summary>The solid color (always fully opaque). Also what is shown when an image or a snapshot is missing.</summary>
    public Brush SolidBrush
    {
        get => _solidBrush;
        private set => SetProperty(ref _solidBrush, value);
    }

    /// <summary>The active cover image, already decoded; null when the cover is not "Image" or the file is unusable.</summary>
    public BitmapSource? Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    public ImageFit ImageFit
    {
        get => _imageFit;
        private set => SetProperty(ref _imageFit, value);
    }

    /// <summary>Blur radius in pixels for a screen 1080 pixels high (about 2 to 60).</summary>
    public double BlurRadius
    {
        get => _blurRadius;
        private set => SetProperty(ref _blurRadius, value);
    }

    /// <summary>True when the message is switched on and has text.</summary>
    public bool MessageVisible
    {
        get => _messageVisible;
        private set => SetProperty(ref _messageVisible, value);
    }

    public string MessageText
    {
        get => _messageText;
        private set => SetProperty(ref _messageText, value);
    }

    /// <summary>Font size for a screen 1080 pixels high.</summary>
    public double MessageFontSize
    {
        get => _messageFontSize;
        private set => SetProperty(ref _messageFontSize, value);
    }

    public Brush MessageBrush
    {
        get => _messageBrush;
        private set => SetProperty(ref _messageBrush, value);
    }

    /// <summary>Dark shadow for light text and the other way round, so the text is readable on any cover.</summary>
    public Color MessageShadowColor
    {
        get => _messageShadowColor;
        private set => SetProperty(ref _messageShadowColor, value);
    }

    public HorizontalAlignment MessageHorizontalAlignment
    {
        get => _messageHorizontalAlignment;
        private set => SetProperty(ref _messageHorizontalAlignment, value);
    }

    public VerticalAlignment MessageVerticalAlignment
    {
        get => _messageVerticalAlignment;
        private set => SetProperty(ref _messageVerticalAlignment, value);
    }

    public TextAlignment MessageTextAlignment
    {
        get => _messageTextAlignment;
        private set => SetProperty(ref _messageTextAlignment, value);
    }

    /// <summary>Converts the 1..100 strength setting into a blur radius (about 2..60 pixels at 1080p).</summary>
    public static double BlurRadiusFromStrength(double strength)
    {
        double clamped = Math.Clamp(double.IsNaN(strength) ? 40 : strength, 1, 100);
        return 2.0 + (clamped - 1.0) * (58.0 / 99.0);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.Cover))
        {
            Reload();
        }
    }

    /// <summary>Reads the cover settings again. Never throws: on any problem the solid color is used.</summary>
    public void Reload()
    {
        try
        {
            CoverSettings cover = _services.Settings.Current.Cover;
            ApplyCover(cover);
        }
        catch (Exception ex)
        {
            Log.Error("Could not apply the cover settings; a plain cover is used.", ex);
        }

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("A cover listener failed.", ex);
        }
    }

    private void ApplyCover(CoverSettings cover)
    {
        Type = cover.Type;
        OnPropertyChanged(nameof(UsesSnapshot));

        SolidBrush = CreateOpaqueBrush(cover.Color, Colors.Black, out bool colorValid);
        if (!colorValid)
        {
            WarnOnce(ref _lastColorWarning, cover.Color ?? "",
                $"\"{cover.Color}\" is not a valid color, so black is used.");
        }
        else
        {
            _lastColorWarning = null;
        }

        ImageFit = cover.ImageFit;
        BlurRadius = BlurRadiusFromStrength(cover.BlurStrength);

        // ----- image -----
        // The active image is decoded even while another cover type is selected, so that
        // switching to "Image" later is instant.
        string path = cover.GetActiveImagePath() ?? "";
        BitmapSource? image = null;
        string? imageError = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            image = ImageLoader.TryLoadCached(path, GetDecodeWidth(), out imageError);
        }
        else
        {
            imageError = "No cover image has been chosen yet.";
        }

        Image = image;

        if (cover.Type == CoverType.Image && image is null)
        {
            WarnOnce(ref _lastImageWarningKey, path, $"{imageError} The solid color is shown instead.");
        }
        else if (image is not null)
        {
            _lastImageWarningKey = null; // a later problem with this file is worth a new message
        }

        // ----- message -----
        MessageSettings message = cover.Message ?? new MessageSettings();
        string text = message.Text ?? "";
        MessageText = text;
        MessageVisible = message.Enabled && !string.IsNullOrWhiteSpace(text);
        MessageFontSize = Math.Clamp(double.IsNaN(message.FontSize) ? 48 : message.FontSize, 8, 300);

        Brush textBrush = CreateOpaqueBrush(message.Color, Colors.White, out _);
        MessageBrush = textBrush;
        Color textColor = textBrush is SolidColorBrush solid ? solid.Color : Colors.White;
        double brightness = (0.299 * textColor.R) + (0.587 * textColor.G) + (0.114 * textColor.B);
        MessageShadowColor = brightness < 110 ? Colors.White : Colors.Black;

        (HorizontalAlignment horizontal, VerticalAlignment vertical) = message.Position switch
        {
            MessagePosition.TopLeft => (HorizontalAlignment.Left, VerticalAlignment.Top),
            MessagePosition.TopCenter => (HorizontalAlignment.Center, VerticalAlignment.Top),
            MessagePosition.TopRight => (HorizontalAlignment.Right, VerticalAlignment.Top),
            MessagePosition.MiddleLeft => (HorizontalAlignment.Left, VerticalAlignment.Center),
            MessagePosition.MiddleRight => (HorizontalAlignment.Right, VerticalAlignment.Center),
            MessagePosition.BottomLeft => (HorizontalAlignment.Left, VerticalAlignment.Bottom),
            MessagePosition.BottomCenter => (HorizontalAlignment.Center, VerticalAlignment.Bottom),
            MessagePosition.BottomRight => (HorizontalAlignment.Right, VerticalAlignment.Bottom),
            _ => (HorizontalAlignment.Center, VerticalAlignment.Center)
        };

        MessageHorizontalAlignment = horizontal;
        MessageVerticalAlignment = vertical;
        MessageTextAlignment = horizontal switch
        {
            HorizontalAlignment.Left => TextAlignment.Left,
            HorizontalAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Center
        };
    }

    /// <summary>Images wider than the widest monitor are scaled down while loading, to save memory.</summary>
    private int GetDecodeWidth()
    {
        try
        {
            IReadOnlyList<MonitorInfo> monitors = _services.Monitors.GetMonitors();
            int widest = monitors.Count > 0 ? monitors.Max(m => m.Width) : 0;
            return Math.Max(widest, 1920);
        }
        catch
        {
            return 3840;
        }
    }

    private static Brush CreateOpaqueBrush(string? colorText, Color fallback, out bool valid)
    {
        valid = false;
        Color color = fallback;

        try
        {
            if (!string.IsNullOrWhiteSpace(colorText) &&
                ColorConverter.ConvertFromString(colorText.Trim()) is Color parsed)
            {
                color = parsed;
                valid = true;
            }
        }
        catch (Exception)
        {
            // Not a color: the fallback is used.
        }

        color.A = 255; // a see-through cover would defeat the purpose
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Tells the user about a problem, but only the first time it appears.</summary>
    private void WarnOnce(ref string? lastKey, string key, string text)
    {
        if (string.Equals(lastKey, key, StringComparison.Ordinal))
        {
            return;
        }

        lastKey = key;
        Log.Warn(text);

        try
        {
            // Sent a moment later: the cover must never wait for a pop-up message.
            Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                try
                {
                    _services.Notifier?.Notify("ScreenCurtain", text, true);
                }
                catch (Exception ex)
                {
                    Log.Error("Could not show a cover warning.", ex);
                }
            }));
        }
        catch (Exception ex)
        {
            Log.Error("Could not schedule a cover warning.", ex);
        }
    }
}
