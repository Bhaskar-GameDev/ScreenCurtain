using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Views;

namespace ScreenCurtain.Services;

/// <summary>
/// Region masks in Mode 1: while the tool is armed and masks are switched on, each enabled mask
/// is a small always-on-top window over its part of the real screen (taskbar, browser tabs...).
/// In Mode 2 the masks are drawn inside the Share Window instead (see ShareWindowService).
/// Black masks are black, Image masks show their picture. A Blur mask cannot blur the live
/// screen behind it in Mode 1 (a window can only do that by hiding itself from screen sharing,
/// which would defeat the mask), so it is drawn as a solid dark grey rectangle.
/// </summary>
public sealed class MaskOverlayService : IStartable, IDisposable
{
    private static readonly Brush BlurStandInBrush = CreateFrozenBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));

    private readonly AppServices _services;
    private readonly Dictionary<string, MaskOverlayWindow> _windows = new(StringComparer.Ordinal);

    private DispatcherTimer? _keepOnTopTimer;
    private bool _started;
    private string? _lastImageWarning;

    public MaskOverlayService(AppServices services)
    {
        _services = services;
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;

        // Slow on purpose, and it only runs while at least one mask is visible.
        _keepOnTopTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _keepOnTopTimer.Tick += (_, _) => KeepOnTop();

        _services.Engine.StateChanged += OnStateChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Monitors.MonitorsChanged += OnMonitorsChanged;

        Refresh();
    }

    private void OnStateChanged(object? sender, EventArgs e) => Refresh();

    private void OnMonitorsChanged(object? sender, EventArgs e) => Refresh();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.Masks) || e.Affects(SettingsSection.Armed) || e.Affects(SettingsSection.Mode))
        {
            Refresh();
        }
    }

    /// <summary>Brings the mask windows in line with the settings: creates, moves, restyles or removes them.</summary>
    private void Refresh()
    {
        try
        {
            AppSettings settings = _services.Settings.Current;
            bool active = _services.Engine.IsArmed
                          && settings.Masks.Enabled
                          && _services.Engine.Mode == CurtainMode.FullCurtain;

            var wanted = new Dictionary<string, (MaskRegion Mask, MonitorInfo Monitor)>(StringComparer.Ordinal);
            if (active)
            {
                foreach (MaskRegion mask in settings.Masks.Regions)
                {
                    if (mask is null || !mask.Enabled || string.IsNullOrWhiteSpace(mask.Id))
                    {
                        continue;
                    }

                    // A mask without a monitor name belongs to the main monitor.
                    // A mask whose monitor is unplugged has nothing to cover right now.
                    MonitorInfo? monitor = string.IsNullOrWhiteSpace(mask.Monitor)
                        ? _services.Monitors.GetPrimary()
                        : _services.Monitors.Find(mask.Monitor);
                    if (monitor is not null)
                    {
                        wanted[mask.Id] = (mask, monitor);
                    }
                }
            }

            // Remove windows whose mask is gone or switched off.
            foreach (string id in _windows.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
            {
                MaskOverlayWindow window = _windows[id];
                _windows.Remove(id);
                CloseWindow(window);
            }

            // While the full curtain is down it has to stay the top window, so existing masks are
            // not pushed in front of it. They stay visible underneath: when the curtain lifts,
            // the masked areas are covered without any gap.
            bool raise = !_services.Engine.IsCurtainOn;

            // Create or update the others.
            foreach (KeyValuePair<string, (MaskRegion Mask, MonitorInfo Monitor)> entry in wanted)
            {
                try
                {
                    if (!_windows.TryGetValue(entry.Key, out MaskOverlayWindow? window))
                    {
                        window = new MaskOverlayWindow();
                        _windows[entry.Key] = window;
                    }

                    ApplyMask(window, entry.Value.Mask, entry.Value.Monitor);
                    window.ShowMask(raise);
                }
                catch (Exception ex)
                {
                    Log.Error("Could not show a mask.", ex);
                }
            }

            if (_windows.Count > 0)
            {
                _keepOnTopTimer?.Start();
            }
            else
            {
                _keepOnTopTimer?.Stop();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Updating the masks failed.", ex);
        }
    }

    private void ApplyMask(MaskOverlayWindow window, MaskRegion mask, MonitorInfo monitor)
    {
        // Fractions of the monitor -> real pixels. Rounded outwards a little rather than leaving a gap.
        int x = monitor.X + (int)Math.Floor(mask.X * monitor.Width);
        int y = monitor.Y + (int)Math.Floor(mask.Y * monitor.Height);
        int right = monitor.X + (int)Math.Ceiling((mask.X + mask.Width) * monitor.Width);
        int bottom = monitor.Y + (int)Math.Ceiling((mask.Y + mask.Height) * monitor.Height);

        x = Math.Clamp(x, monitor.X, monitor.X + monitor.Width - 1);
        y = Math.Clamp(y, monitor.Y, monitor.Y + monitor.Height - 1);
        right = Math.Clamp(right, x + 1, monitor.X + monitor.Width);
        bottom = Math.Clamp(bottom, y + 1, monitor.Y + monitor.Height);

        Brush color = Brushes.Black;
        ImageSource? picture = null;

        switch (mask.Style)
        {
            case MaskStyle.Image:
                picture = LoadMaskImage(mask.ImagePath, monitor.Width);
                break;

            case MaskStyle.Blur:
                color = BlurStandInBrush;
                break;
        }

        window.SetAppearance(color, picture);
        window.SetBounds(x, y, right - x, bottom - y);
    }

    /// <summary>The mask picture, or null (the mask is then black) when the file is missing or unreadable.</summary>
    private BitmapSource? LoadMaskImage(string? path, int maxWidth)
    {
        BitmapSource? image = ImageLoader.TryLoadCached(path, Math.Max(maxWidth, 640), out string? error);
        if (image is null && !string.IsNullOrWhiteSpace(path) && !string.Equals(_lastImageWarning, path, StringComparison.OrdinalIgnoreCase))
        {
            _lastImageWarning = path;
            Log.Warn($"Mask image unusable ({error}); the mask is black instead.");
            try
            {
                _services.Notifier.Notify("ScreenCurtain",
                    $"A mask image could not be opened, so that mask is black instead: {path}", true);
            }
            catch (Exception ex)
            {
                Log.Error("Could not show the mask image warning.", ex);
            }
        }

        return image;
    }

    private void KeepOnTop()
    {
        try
        {
            // While the Mode 1 curtain is down it must be the top window; the masks are covered
            // by it anyway and come back to the top as soon as it lifts (see Refresh).
            if (_services.Engine.IsCurtainOn)
            {
                return;
            }

            foreach (MaskOverlayWindow window in _windows.Values.ToList())
            {
                try
                {
                    window.KeepOnTop();
                }
                catch (Exception ex)
                {
                    Log.Error("Keeping a mask on top failed.", ex);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Keeping the masks on top failed.", ex);
        }
    }

    private static void CloseWindow(MaskOverlayWindow window)
    {
        try
        {
            window.CloseForGood();
        }
        catch (Exception ex)
        {
            Log.Error("Could not close a mask window.", ex);
        }
    }

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        try
        {
            _services.Engine.StateChanged -= OnStateChanged;
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Monitors.MonitorsChanged -= OnMonitorsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the mask service.", ex);
        }

        _keepOnTopTimer?.Stop();
        foreach (MaskOverlayWindow window in _windows.Values.ToList())
        {
            CloseWindow(window);
        }
        _windows.Clear();
    }
}
