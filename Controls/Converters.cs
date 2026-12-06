using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace ScreenCurtain.Controls;

// =====================================================================================
//  Small helpers that translate a view model value into something the screen can show.
//  They are created once in Themes/Controls.xaml and used from every page, for example:
//      Visibility="{Binding HasImage, Converter={StaticResource BoolToVisibility}}"
//  None of them ever throws: a value they do not understand gives a harmless default.
// =====================================================================================

/// <summary>true shows the element, false removes it from the layout.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Visible;
}

/// <summary>The opposite of <see cref="BoolToVisibilityConverter"/>: true removes the element, false shows it.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}

/// <summary>Turns true into false and false into true (in both directions).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}

/// <summary>Removes an element from the layout while its text (or object) is missing or empty.</summary>
public sealed class NullOrEmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool empty = value is null || (value is string text && text.Length == 0);
        return empty ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing; // one-way only
}

/// <summary>Turns color text such as "#FF8800" into a brush. Text that is not a color gives black.</summary>
public sealed class ColorStringToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ToBrush(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is SolidColorBrush brush ? ToText(brush.Color) : Binding.DoNothing;

    /// <summary>A brush for the color text; black when the text is not a color. Never throws.</summary>
    public static SolidColorBrush ToBrush(string? text)
    {
        if (!TryParseColor(text, out Color color))
        {
            return Brushes.Black;
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze(); // frozen brushes are cheaper and can be used from any thread
        return brush;
    }

    /// <summary>"#RRGGBB" for a color.</summary>
    public static string ToText(Color color) =>
        "#" + color.R.ToString("X2", CultureInfo.InvariantCulture)
            + color.G.ToString("X2", CultureInfo.InvariantCulture)
            + color.B.ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads "#RRGGBB" (also accepted: "RRGGBB", "#RGB" and "#AARRGGBB").
    /// Returns false, with black as the result, for anything else.
    /// </summary>
    public static bool TryParseColor(string? text, out Color color)
    {
        color = Colors.Black;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string hex = text.Trim();
        if (hex.StartsWith('#'))
        {
            hex = hex.Substring(1);
        }

        if (hex.Length == 3)
        {
            // Short form: "#F80" means "#FF8800".
            hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
        }

        if (hex.Length != 6 && hex.Length != 8)
        {
            return false;
        }

        if (!uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint number))
        {
            return false;
        }

        byte alpha = hex.Length == 8 ? (byte)(number >> 24) : (byte)0xFF;
        color = Color.FromArgb(alpha, (byte)(number >> 16), (byte)(number >> 8), (byte)number);
        return true;
    }
}

/// <summary>
/// Connects a group of radio buttons (or segments) to one enum property: each button names
/// its value in ConverterParameter and is checked while the property has that value.
/// Clicking a button writes its value back; un-checking the others writes nothing.
/// </summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string? current = value?.ToString();
        string? wanted = parameter?.ToString();

        return current is not null
               && wanted is not null
               && string.Equals(current, wanted.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        // Only the button that was just checked reports its value.
        if (value is not true || parameter is null)
        {
            return Binding.DoNothing;
        }

        try
        {
            Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            string? name = parameter.ToString();

            if (name is null || !enumType.IsEnum)
            {
                return Binding.DoNothing;
            }

            return Enum.TryParse(enumType, name.Trim(), ignoreCase: true, out object? parsed) && parsed is not null
                ? parsed
                : Binding.DoNothing;
        }
        catch (Exception)
        {
            return Binding.DoNothing; // a wrong name in XAML must not crash the page
        }
    }
}
