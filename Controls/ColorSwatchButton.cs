using System;
using System.Windows;
using System.Windows.Controls;
using ScreenCurtain.Services;
using Drawing = System.Drawing;
using MediaColor = System.Windows.Media.Color;
using WinForms = System.Windows.Forms;

namespace ScreenCurtain.Controls;

/// <summary>
/// A small button that shows a color; clicking it opens the Windows color picker.
/// The color is text such as "#FF8800", so it can be bound directly to a setting:
///     &lt;controls:ColorSwatchButton Color="{Binding CoverColor}" /&gt;
/// (the binding is two-way by default). Its look comes from Themes/Controls.xaml.
/// </summary>
public class ColorSwatchButton : Button
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color),
        typeof(string),
        typeof(ColorSwatchButton),
        new FrameworkPropertyMetadata(
            "#000000",
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnColorChanged));

    public ColorSwatchButton()
    {
        // The control paints itself with the chosen color through its own Background.
        Background = ColorStringToBrushConverter.ToBrush(Color);
    }

    /// <summary>The color as text, "#RRGGBB". Text that is not a color is shown as black.</summary>
    public string Color
    {
        get => (string)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    private static void OnColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorSwatchButton button)
        {
            button.Background = ColorStringToBrushConverter.ToBrush(e.NewValue as string);
        }
    }

    protected override void OnClick()
    {
        base.OnClick();

        try
        {
            // Inside this class the word "Color" means the property, so the color type has its own name here.
            ColorStringToBrushConverter.TryParseColor(Color, out MediaColor current);

            using var dialog = new WinForms.ColorDialog
            {
                FullOpen = true,
                Color = Drawing.Color.FromArgb(current.R, current.G, current.B)
            };

            if (dialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                Drawing.Color picked = dialog.Color;
                string text = ColorStringToBrushConverter.ToText(MediaColor.FromRgb(picked.R, picked.G, picked.B));

                // SetCurrentValue keeps a {Binding} on Color alive and passes the new color to the setting.
                SetCurrentValue(ColorProperty, text);
            }
        }
        catch (Exception ex)
        {
            Log.Error("The color picker could not be shown.", ex);
        }
    }
}
