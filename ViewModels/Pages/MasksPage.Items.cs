using System;
using System.IO;
using System.Windows;
using ScreenCurtain.Models;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// One mask rectangle on the Masks page. It keeps a working copy of the mask so the editor can
/// move it smoothly while the mouse is dragged; the copy is written to the settings when the
/// drag ends (CommitBounds) or as soon as one of the other properties changes.
/// Position and size are fractions (0..1) of the monitor, exactly as they are saved.
/// </summary>
public sealed class MaskItemViewModel : ObservableObject
{
    /// <summary>Smallest allowed width / height (the same limit the settings file uses).</summary>
    public const double MinimumSize = 0.005;

    private readonly MasksPageViewModel _owner;
    private double _x;
    private double _y;
    private double _width;
    private double _height;
    private MaskStyle _style;
    private string _imagePath;
    private bool _enabled;

    public MaskItemViewModel(MasksPageViewModel owner, MaskRegion region)
    {
        _owner = owner;
        Id = region.Id;
        _style = region.Style;
        _imagePath = region.ImagePath ?? "";
        _enabled = region.Enabled;
        ApplyBounds(region.X, region.Y, region.Width, region.Height);
    }

    /// <summary>Id of the saved mask this item belongs to.</summary>
    public string Id { get; }

    public double X => _x;

    public double Y => _y;

    public double Width => _width;

    public double Height => _height;

    /// <summary>The rectangle as fractions of the monitor.</summary>
    public Rect Bounds => new Rect(_x, _y, _width, _height);

    /// <summary>
    /// Moves or resizes the rectangle on screen only (used by the editor while dragging).
    /// Values are forced into the picture. Call <see cref="CommitBounds"/> when the drag ends.
    /// </summary>
    public void SetBounds(double x, double y, double width, double height)
    {
        ApplyBounds(x, y, width, height);
        OnPropertyChanged(nameof(Summary));
        _owner.RequestRedraw();
    }

    /// <summary>Saves the current rectangle and applies it everywhere.</summary>
    public void CommitBounds() => _owner.WriteMask(this);

    public MaskStyle Style
    {
        get => _style;
        set
        {
            if (_style == value)
            {
                return;
            }

            _style = value;
            _owner.WriteMask(this);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBlack));
            OnPropertyChanged(nameof(IsBlur));
            OnPropertyChanged(nameof(IsImage));
            OnPropertyChanged(nameof(StyleName));
            OnPropertyChanged(nameof(ImageNote));
        }
    }

    // The three properties below feed the style chooser (three buttons, one is "pressed").
    // A button that is released sends "false", which is ignored: only the pressed one counts.

    public bool IsBlack
    {
        get => _style == MaskStyle.Black;
        set { if (value) Style = MaskStyle.Black; }
    }

    public bool IsBlur
    {
        get => _style == MaskStyle.Blur;
        set { if (value) Style = MaskStyle.Blur; }
    }

    public bool IsImage
    {
        get => _style == MaskStyle.Image;
        set { if (value) Style = MaskStyle.Image; }
    }

    /// <summary>Short name of the style, drawn inside the rectangle in the editor.</summary>
    public string StyleName => _style switch
    {
        MaskStyle.Blur => "Blur",
        MaskStyle.Image => "Picture",
        _ => "Black"
    };

    /// <summary>Full path of the picture used by an Image mask ("" = none chosen).</summary>
    public string ImagePath
    {
        get => _imagePath;
        set
        {
            string cleaned = value ?? "";
            if (_imagePath == cleaned)
            {
                return;
            }

            _imagePath = cleaned;
            _owner.WriteMask(this);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ImageFileName));
            OnPropertyChanged(nameof(ImageNote));
        }
    }

    /// <summary>Only the file name of the picture, for display.</summary>
    public string ImageFileName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_imagePath))
            {
                return "No picture chosen";
            }

            try
            {
                return Path.GetFileName(_imagePath);
            }
            catch (Exception)
            {
                return _imagePath;
            }
        }
    }

    /// <summary>A warning about the picture of an Image mask, or "" when everything is fine.</summary>
    public string ImageNote
    {
        get
        {
            if (_style != MaskStyle.Image)
            {
                return "";
            }

            if (string.IsNullOrWhiteSpace(_imagePath))
            {
                return "Choose a picture for this mask. Until then the mask is black.";
            }

            // File.Exists never throws; it simply answers false for unusable paths.
            return File.Exists(_imagePath) ? "" : "The picture file was not found, so the mask is black. Choose the picture again.";
        }
    }

    /// <summary>The on/off switch of this one mask.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            _owner.WriteMask(this);
            OnPropertyChanged();
        }
    }

    /// <summary>Where the mask is, in plain words.</summary>
    public string Summary =>
        $"Starts {_x * 100:0}% from the left and {_y * 100:0}% from the top. " +
        $"Size: {_width * 100:0}% of the width, {_height * 100:0}% of the height.";

    /// <summary>Stores the rectangle after forcing it into the picture (never throws, never stores NaN).</summary>
    private void ApplyBounds(double x, double y, double width, double height)
    {
        if (double.IsNaN(x) || double.IsInfinity(x)) x = 0;
        if (double.IsNaN(y) || double.IsInfinity(y)) y = 0;
        if (double.IsNaN(width) || double.IsInfinity(width)) width = MinimumSize;
        if (double.IsNaN(height) || double.IsInfinity(height)) height = MinimumSize;

        _width = Math.Clamp(width, MinimumSize, 1);
        _height = Math.Clamp(height, MinimumSize, 1);
        _x = Math.Clamp(x, 0, 1 - _width);
        _y = Math.Clamp(y, 0, 1 - _height);
    }
}
