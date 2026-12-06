using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The Cover page: what viewers see while the curtain is on (solid color, image, blur or
/// freeze) and the optional text message on top. Every change is applied and saved at once.
/// </summary>
public sealed class CoverPageViewModel : PageViewModel
{
    /// <summary>What the user is typing in the color box; null = show the saved color.</summary>
    private string? _colorText;

    private string _colorError = "";
    private string _imageMessage = "";

    public CoverPageViewModel(AppServices services)
        : base(services, "Cover", "")
    {
        NextImageCommand = new RelayCommand(NextImage);
    }

    // ------------------------------------------------------------------ cover type

    public CoverType CoverType
    {
        get => Settings.Cover.Type;
        set
        {
            if (Settings.Cover.Type == value)
            {
                return;
            }

            Settings.Cover.Type = value;
            Commit(SettingsSection.Cover);
            RaiseTypeDependents();
        }
    }

    public bool IsSolid => Settings.Cover.Type == CoverType.Solid;
    public bool IsImage => Settings.Cover.Type == CoverType.Image;
    public bool IsBlur => Settings.Cover.Type == CoverType.Blur;
    public bool IsFreeze => Settings.Cover.Type == CoverType.Freeze;

    private void RaiseTypeDependents()
    {
        OnPropertyChanged(nameof(IsSolid));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(IsBlur));
        OnPropertyChanged(nameof(IsFreeze));
    }

    // ------------------------------------------------------------------ solid color

    /// <summary>The solid cover color as "#RRGGBB" (used by the color button).</summary>
    public string Color
    {
        get => Settings.Cover.Color;
        set
        {
            if (!TryNormalizeColor(value, out string color))
            {
                return;
            }

            _colorText = null;
            _colorError = "";

            if (!string.Equals(color, Settings.Cover.Color, StringComparison.OrdinalIgnoreCase))
            {
                Settings.Cover.Color = color;
                Commit(SettingsSection.Cover);
            }

            OnPropertyChanged(nameof(ColorText));
            OnPropertyChanged(nameof(ColorError));
        }
    }

    /// <summary>
    /// The text box next to the color button. While the text is not a complete color yet it is
    /// simply kept as typed (and a hint is shown); the moment it is complete it is applied.
    /// </summary>
    public string ColorText
    {
        get => _colorText ?? Settings.Cover.Color;
        set
        {
            _colorText = value ?? "";

            if (TryNormalizeColor(_colorText, out string color))
            {
                _colorError = "";
                if (!string.Equals(color, Settings.Cover.Color, StringComparison.OrdinalIgnoreCase))
                {
                    Settings.Cover.Color = color;
                    Services.Settings.NotifyChanged(SettingsSection.Cover, this);
                    OnPropertyChanged(nameof(Color));
                }
            }
            else
            {
                _colorError = "Type a color like #1A2B3C: a # followed by six digits or letters A to F.";
            }

            OnPropertyChanged(nameof(ColorError));
        }
    }

    public string ColorError => _colorError;

    /// <summary>Accepts "#RRGGBB" or "RRGGBB" (and "#AARRGGBB", dropping the transparency part).</summary>
    private static bool TryNormalizeColor(string? text, out string color)
    {
        color = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string hex = text.Trim().TrimStart('#');
        if (hex.Length == 8)
        {
            hex = hex.Substring(2);
        }

        if (hex.Length != 6 || !hex.All(Uri.IsHexDigit))
        {
            return false;
        }

        color = "#" + hex.ToUpperInvariant();
        return true;
    }

    // ------------------------------------------------------------------ images

    public ObservableCollection<CoverImageItem> Images { get; } = new();

    public bool HasImages => Images.Count > 0;

    public bool HasNoImages => Images.Count == 0;

    /// <summary>A note about the last "Add" (for example files that were skipped), or "".</summary>
    public string ImageMessage
    {
        get => _imageMessage;
        private set => SetProperty(ref _imageMessage, value);
    }

    public ImageFit ImageFit
    {
        get => Settings.Cover.ImageFit;
        set
        {
            if (Settings.Cover.ImageFit == value)
            {
                return;
            }

            Settings.Cover.ImageFit = value;
            Commit(SettingsSection.Cover);
        }
    }

    public RelayCommand NextImageCommand { get; }

    /// <summary>Called by the page after the user picked files in the "Add images" dialog.</summary>
    public void AddImages(IEnumerable<string>? paths)
    {
        if (paths is null)
        {
            return;
        }

        try
        {
            CoverSettings cover = Settings.Cover;
            int firstNew = -1;
            int skipped = 0;

            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (cover.ImagePresets.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }

                cover.ImagePresets.Add(path);
                if (firstNew < 0)
                {
                    firstNew = cover.ImagePresets.Count - 1;
                }
            }

            if (firstNew >= 0)
            {
                // Show the newly added picture right away: that is why it was added.
                cover.ActiveImageIndex = firstNew;
                ImageMessage = skipped > 0 ? "Images that were already in the list were not added again." : "";
                CommitCover();
            }
            else if (skipped > 0)
            {
                ImageMessage = "That image is already in the list.";
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not add cover images.", ex);
            ImageMessage = "The images could not be added.";
        }
    }

    private void UseImage(int index, string path)
    {
        try
        {
            CoverSettings cover = Settings.Cover;
            index = FindImage(cover, index, path);
            if (index < 0 || cover.ActiveImageIndex == index)
            {
                return;
            }

            cover.ActiveImageIndex = index;
            ImageMessage = "";
            CommitCover();
        }
        catch (Exception ex)
        {
            Log.Error("Could not select the cover image.", ex);
        }
    }

    private void RemoveImage(int index, string path)
    {
        try
        {
            CoverSettings cover = Settings.Cover;
            index = FindImage(cover, index, path);
            if (index < 0)
            {
                return;
            }

            cover.ImagePresets.RemoveAt(index);

            // Keep the same picture active when one above it in the list was removed.
            if (index < cover.ActiveImageIndex)
            {
                cover.ActiveImageIndex--;
            }

            cover.ActiveImageIndex = cover.ImagePresets.Count == 0
                ? 0
                : Math.Clamp(cover.ActiveImageIndex, 0, cover.ImagePresets.Count - 1);

            ImageMessage = "";
            CommitCover();
        }
        catch (Exception ex)
        {
            Log.Error("Could not remove the cover image.", ex);
        }
    }

    /// <summary>Finds the saved image a list row stands for (the row may be a moment out of date).</summary>
    private static int FindImage(CoverSettings cover, int index, string path)
    {
        if (index >= 0 && index < cover.ImagePresets.Count &&
            string.Equals(cover.ImagePresets[index], path, StringComparison.OrdinalIgnoreCase))
        {
            return index;
        }

        return cover.ImagePresets.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
    }

    private void NextImage()
    {
        // The engine saves the new choice and tells everybody; this page hears it as a change made elsewhere.
        PageGuard.Run(() => Services.Engine.NextImagePreset(), "show the next cover image");
    }

    /// <summary>Applies and saves a change to the image list, then redraws the list.</summary>
    private void CommitCover()
    {
        Services.Settings.NotifyChanged(SettingsSection.Cover, this);
        RebuildImages();
    }

    private void RebuildImages()
    {
        CoverSettings cover = Settings.Cover;
        Images.Clear();

        for (int i = 0; i < cover.ImagePresets.Count; i++)
        {
            string path = cover.ImagePresets[i] ?? "";
            int index = i;

            Images.Add(new CoverImageItem(
                index,
                path,
                SafeFileName(path),
                isActive: index == cover.ActiveImageIndex,
                isMissing: !SafeFileExists(path),
                useCommand: new RelayCommand(() => UseImage(index, path)),
                removeCommand: new RelayCommand(() => RemoveImage(index, path))));
        }

        OnPropertyChanged(nameof(HasImages));
        OnPropertyChanged(nameof(HasNoImages));
    }

    private static string SafeFileName(string path)
    {
        try
        {
            string name = Path.GetFileName(path);
            return string.IsNullOrEmpty(name) ? path : name;
        }
        catch (Exception)
        {
            return path;
        }
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ blur

    /// <summary>1 (light) to 100 (very strong).</summary>
    public double BlurStrength
    {
        get => Settings.Cover.BlurStrength;
        set
        {
            if (double.IsNaN(value))
            {
                return;
            }

            double strength = Math.Round(Math.Clamp(value, 1, 100));
            if (strength == Settings.Cover.BlurStrength)
            {
                return;
            }

            Settings.Cover.BlurStrength = strength;
            Commit(SettingsSection.Cover);
            OnPropertyChanged(nameof(BlurStrengthText));
        }
    }

    public string BlurStrengthText => Settings.Cover.BlurStrength.ToString("0", CultureInfo.CurrentCulture);

    // ------------------------------------------------------------------ text message

    public bool MessageEnabled
    {
        get => Settings.Cover.Message.Enabled;
        set
        {
            if (Settings.Cover.Message.Enabled == value)
            {
                return;
            }

            Settings.Cover.Message.Enabled = value;
            Commit(SettingsSection.Cover);
        }
    }

    public string MessageText
    {
        get => Settings.Cover.Message.Text;
        set
        {
            string text = value ?? "";
            if (Settings.Cover.Message.Text == text)
            {
                return;
            }

            Settings.Cover.Message.Text = text;
            Commit(SettingsSection.Cover);
        }
    }

    public double MessageFontSize
    {
        get => Settings.Cover.Message.FontSize;
        set
        {
            if (double.IsNaN(value))
            {
                return;
            }

            double size = Math.Round(Math.Clamp(value, 12, 200));
            if (size == Settings.Cover.Message.FontSize)
            {
                return;
            }

            Settings.Cover.Message.FontSize = size;
            Commit(SettingsSection.Cover);
            OnPropertyChanged(nameof(MessageFontSizeText));
        }
    }

    public string MessageFontSizeText => Settings.Cover.Message.FontSize.ToString("0", CultureInfo.CurrentCulture);

    /// <summary>Text color as "#RRGGBB" (set by the color button).</summary>
    public string MessageColor
    {
        get => Settings.Cover.Message.Color;
        set
        {
            if (!TryNormalizeColor(value, out string color) ||
                string.Equals(color, Settings.Cover.Message.Color, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Settings.Cover.Message.Color = color;
            Commit(SettingsSection.Cover);
        }
    }

    public MessagePosition MessagePosition
    {
        get => Settings.Cover.Message.Position;
        set
        {
            if (Settings.Cover.Message.Position == value)
            {
                return;
            }

            Settings.Cover.Message.Position = value;
            Commit(SettingsSection.Cover);
        }
    }

    // ------------------------------------------------------------------ refreshing

    protected override void OnActivated()
    {
        RefreshAll();
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        // The cover can change without this page: hotkey "switch cover type", a profile, a reset.
        if (section == SettingsSection.All || section == SettingsSection.Cover)
        {
            RefreshAll();
        }
    }

    private void RefreshAll()
    {
        try
        {
            _colorText = null;
            _colorError = "";
            RebuildImages();
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("Could not refresh the Cover page.", ex);
        }
    }
}
