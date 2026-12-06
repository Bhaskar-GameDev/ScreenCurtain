using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain.Controls;

/// <summary>
/// Draws the connected monitors to scale, in the arrangement Windows uses. Monitors the Mode 1
/// curtain covers are filled with the accent color, and the one Mode 2 mirrors is labelled.
/// Clicking a monitor runs <see cref="ToggleCommand"/> with the monitor's Windows device name.
/// </summary>
public partial class MonitorDiagram : UserControl
{
    /// <summary>Free space kept around the drawing, in screen units.</summary>
    private const double DrawingPadding = 14;

    /// <summary>Gap left between two monitors that touch each other.</summary>
    private const double Gap = 3;

    /// <summary>The monitors to draw. Give it a NEW list when something changed; that triggers the redraw.</summary>
    public static readonly DependencyProperty MonitorsProperty = DependencyProperty.Register(
        nameof(Monitors),
        typeof(IReadOnlyList<MonitorDiagramItem>),
        typeof(MonitorDiagram),
        new PropertyMetadata(null, OnMonitorsChanged));

    /// <summary>Runs when a monitor is clicked; the parameter is its device name (a string).</summary>
    public static readonly DependencyProperty ToggleCommandProperty = DependencyProperty.Register(
        nameof(ToggleCommand),
        typeof(ICommand),
        typeof(MonitorDiagram),
        new PropertyMetadata(null));

    public MonitorDiagram()
    {
        InitializeComponent();
    }

    public IReadOnlyList<MonitorDiagramItem>? Monitors
    {
        get => (IReadOnlyList<MonitorDiagramItem>?)GetValue(MonitorsProperty);
        set => SetValue(MonitorsProperty, value);
    }

    public ICommand? ToggleCommand
    {
        get => (ICommand?)GetValue(ToggleCommandProperty);
        set => SetValue(ToggleCommandProperty, value);
    }

    private static void OnMonitorsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MonitorDiagram diagram)
        {
            diagram.Redraw();
        }
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Redraw();
    }

    /// <summary>Throws the old drawing away and draws every monitor again, scaled to fit.</summary>
    private void Redraw()
    {
        try
        {
            if (Surface is null || EmptyText is null)
            {
                return;
            }

            Surface.Children.Clear();

            List<MonitorDiagramItem> monitors = (Monitors ?? Array.Empty<MonitorDiagramItem>())
                .Where(m => m is not null && m.Width > 0 && m.Height > 0)
                .ToList();

            EmptyText.Visibility = monitors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            double availableWidth = Surface.ActualWidth - 2 * DrawingPadding;
            double availableHeight = Surface.ActualHeight - 2 * DrawingPadding;
            if (monitors.Count == 0 || availableWidth <= 10 || availableHeight <= 10)
            {
                return; // nothing to draw, or the control has no size yet (SizeChanged calls again)
            }

            // The rectangle around all monitors, in real pixels.
            double left = monitors.Min(m => (double)m.X);
            double top = monitors.Min(m => (double)m.Y);
            double right = monitors.Max(m => (double)m.X + m.Width);
            double bottom = monitors.Max(m => (double)m.Y + m.Height);
            double totalWidth = Math.Max(1, right - left);
            double totalHeight = Math.Max(1, bottom - top);

            // One scale for both directions keeps the proportions; then center the drawing.
            double scale = Math.Min(availableWidth / totalWidth, availableHeight / totalHeight);
            double offsetX = DrawingPadding + (availableWidth - totalWidth * scale) / 2;
            double offsetY = DrawingPadding + (availableHeight - totalHeight * scale) / 2;

            foreach (MonitorDiagramItem monitor in monitors)
            {
                double width = Math.Max(8, monitor.Width * scale - Gap);
                double height = Math.Max(8, monitor.Height * scale - Gap);

                FrameworkElement box = CreateMonitorBox(monitor, width, height);
                Canvas.SetLeft(box, offsetX + (monitor.X - left) * scale + Gap / 2);
                Canvas.SetTop(box, offsetY + (monitor.Y - top) * scale + Gap / 2);
                Surface.Children.Add(box);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not draw the monitor diagram.", ex);
        }
    }

    private FrameworkElement CreateMonitorBox(MonitorDiagramItem monitor, double width, double height)
    {
        // Brushes are looked up by name so they follow the dark / light theme.
        string textBrushKey = monitor.IsCovered ? "Brush.OnAccent" : "Brush.Text";

        var lines = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        lines.Children.Add(CreateLine(monitor.Number.ToString(), 26, FontWeights.SemiBold, textBrushKey));
        lines.Children.Add(CreateLine($"{monitor.Width} x {monitor.Height}", 12, FontWeights.Normal, textBrushKey));

        if (monitor.IsPrimary)
        {
            lines.Children.Add(CreateLine("main", 12, FontWeights.Normal, textBrushKey));
        }

        lines.Children.Add(CreateLine(
            monitor.IsCovered ? "curtain covers it" : "not covered",
            12,
            FontWeights.Normal,
            textBrushKey));

        if (monitor.IsMirror)
        {
            lines.Children.Add(CreateLine("Mode 2 mirror", 12, FontWeights.SemiBold, textBrushKey));
        }

        // The Viewbox shrinks the text when a monitor is drawn very small, instead of cutting it off.
        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            Margin = new Thickness(4),
            Child = lines
        };

        var box = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(monitor.IsMirror ? 3 : 1.5),
            Cursor = Cursors.Hand,
            Child = viewbox,
            Tag = monitor.DeviceName,
            ToolTip = monitor.IsCovered
                ? "Click to stop covering this monitor in Mode 1"
                : "Click to cover this monitor in Mode 1"
        };

        box.SetResourceReference(Border.BackgroundProperty, monitor.IsCovered ? "Brush.Accent" : "Brush.Card");
        box.SetResourceReference(Border.BorderBrushProperty, monitor.IsMirror ? "Brush.Success" : "Brush.ControlBorder");
        box.MouseLeftButtonUp += OnMonitorClicked;

        return box;
    }

    private static TextBlock CreateLine(string text, double fontSize, FontWeight weight, string brushKey)
    {
        var line = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = weight,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        line.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return line;
    }

    private void OnMonitorClicked(object sender, MouseButtonEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: string deviceName })
            {
                ICommand? command = ToggleCommand;
                if (command is not null && command.CanExecute(deviceName))
                {
                    command.Execute(deviceName);
                }

                e.Handled = true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not handle the click on a monitor.", ex);
        }
    }
}
