using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenCurtain.Services;

/// <summary>Loads a cover or mask image fully into memory so showing it later is instant.</summary>
public static class ImageLoader
{
    private const int MaxCachedImages = 8;

    // Decoded pictures by "file + date + size + width". Used on the UI thread only.
    private static readonly Dictionary<string, BitmapSource> Cache = new();

    /// <summary>
    /// Like <see cref="TryLoad"/>, but remembers the decoded picture, so cycling through the saved
    /// images (or moving a slider) does not read the file again. A changed file is noticed
    /// because its date and size are part of the key. Call on the UI thread only.
    /// </summary>
    public static BitmapSource? TryLoadCached(string? path, int maxPixelWidth, out string? error)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No cover image has been chosen yet.";
            return null;
        }

        string key = BuildCacheKey(path, maxPixelWidth);
        if (Cache.TryGetValue(key, out BitmapSource? cached))
        {
            error = null;
            return cached;
        }

        BitmapSource? image = TryLoad(path, maxPixelWidth, out error);
        if (image is not null)
        {
            if (Cache.Count >= MaxCachedImages)
            {
                Cache.Clear(); // simple and good enough: a handful of images at most
            }
            Cache[key] = image;
        }

        return image;
    }

    private static string BuildCacheKey(string path, int maxPixelWidth)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists
                ? $"{file.FullName}|{file.LastWriteTimeUtc.Ticks}|{file.Length}|{maxPixelWidth}"
                : $"{path}|missing|{maxPixelWidth}";
        }
        catch
        {
            return $"{path}|unknown|{maxPixelWidth}";
        }
    }

    /// <summary>
    /// Returns the image, or null with a readable reason. Never throws.
    /// Images wider than <paramref name="maxPixelWidth"/> are scaled down while loading to save memory.
    /// </summary>
    public static BitmapSource? TryLoad(string? path, int maxPixelWidth, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No cover image has been chosen yet.";
            return null;
        }

        try
        {
            if (!File.Exists(path))
            {
                error = $"The cover image was not found: {path}";
                return null;
            }

            // Read the whole file first: the file is not kept locked and can be replaced or deleted later.
            byte[] bytes = File.ReadAllBytes(path);

            int sourceWidth;
            int exifOrientation;
            using (var probeStream = new MemoryStream(bytes))
            {
                BitmapFrame frame = BitmapFrame.Create(probeStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                sourceWidth = frame.PixelWidth;
                exifOrientation = ReadExifOrientation(frame);
            }

            var bitmap = new BitmapImage();
            using (var stream = new MemoryStream(bytes))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad; // decode now, not when first shown
                bitmap.StreamSource = stream;
                if (maxPixelWidth > 0 && sourceWidth > maxPixelWidth)
                {
                    bitmap.DecodePixelWidth = maxPixelWidth;
                }
                bitmap.EndInit();
            }

            BitmapSource result = ApplyOrientation(bitmap, exifOrientation);
            result = NormalizeDpi(result);
            if (result.CanFreeze && !result.IsFrozen)
            {
                result.Freeze();
            }
            return result;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not load image '{path}'.", ex);
            error = $"The cover image could not be opened: {path}";
            return null;
        }
    }

    /// <summary>Phone photos store their rotation as a tag instead of rotating the pixels.</summary>
    private static int ReadExifOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata &&
                metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort orientation)
            {
                return orientation;
            }
        }
        catch
        {
            // Not a JPEG or no orientation tag: nothing to do.
        }

        return 1;
    }

    private static BitmapSource ApplyOrientation(BitmapSource source, int exifOrientation)
    {
        double angle = exifOrientation switch
        {
            3 => 180,
            6 => 90,
            8 => 270,
            _ => 0
        };

        return angle == 0 ? source : new TransformedBitmap(source, new RotateTransform(angle));
    }

    /// <summary>
    /// Makes one image pixel equal one screen unit, so "Center" shows the image at its true size
    /// whatever DPI value happens to be stored inside the file.
    /// </summary>
    private static BitmapSource NormalizeDpi(BitmapSource source)
    {
        if (Math.Abs(source.DpiX - 96.0) < 0.5 && Math.Abs(source.DpiY - 96.0) < 0.5)
        {
            return source;
        }

        var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        int width = converted.PixelWidth;
        int height = converted.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
    }
}
