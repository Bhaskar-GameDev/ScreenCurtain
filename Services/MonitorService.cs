using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenCurtain.Models;
using WinForms = System.Windows.Forms;

namespace ScreenCurtain.Services;

/// <summary>Lists the connected monitors and reports when they change (plugged, unplugged, resolution).</summary>
public sealed class MonitorService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;

    /// <summary>Raised on the UI thread, shortly after Windows reports a display change.</summary>
    public event EventHandler? MonitorsChanged;

    public MonitorService()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;

        // Display changes arrive in bursts; wait until they settle before reacting.
        _debounce = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            MonitorsChanged?.Invoke(this, EventArgs.Empty);
        };

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        try
        {
            return WinForms.Screen.AllScreens
                .Select((s, index) => new MonitorInfo(
                    s.DeviceName,
                    NumberFromDeviceName(s.DeviceName, index + 1),
                    s.Bounds.X,
                    s.Bounds.Y,
                    s.Bounds.Width,
                    s.Bounds.Height,
                    s.Primary))
                .OrderBy(m => m.Number)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Could not list monitors.", ex);
            return Array.Empty<MonitorInfo>();
        }
    }

    /// <summary>The monitor with this Windows device name, or null if it is not connected.</summary>
    public MonitorInfo? Find(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        return GetMonitors().FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The main monitor (or the first one), or null when no monitor is connected.</summary>
    public MonitorInfo? GetPrimary()
    {
        IReadOnlyList<MonitorInfo> all = GetMonitors();
        return all.FirstOrDefault(m => m.IsPrimary) ?? all.FirstOrDefault();
    }

    /// <summary>The monitor Mode 2 mirrors: the saved choice if connected, otherwise the main monitor.</summary>
    public MonitorInfo? GetMirrorMonitor(MonitorSettings settings) => Find(settings.MirrorMonitor) ?? GetPrimary();

    /// <summary>The monitors the Mode 1 curtain covers. An unusable choice means "all": better too much than too little.</summary>
    public IReadOnlyList<MonitorInfo> GetCoveredMonitors(MonitorSettings settings)
    {
        IReadOnlyList<MonitorInfo> all = GetMonitors();
        if (settings.CoverAllMonitors)
        {
            return all;
        }

        List<MonitorInfo> chosen = all
            .Where(m => settings.SelectedMonitors.Contains(m.DeviceName, StringComparer.OrdinalIgnoreCase))
            .ToList();
        return chosen.Count > 0 ? chosen : all;
    }

    /// <summary>"\\.\DISPLAY2" becomes 2, which usually matches the number Windows shows in Display settings.</summary>
    private static int NumberFromDeviceName(string deviceName, int fallback)
    {
        int end = deviceName.Length;
        int start = end;
        while (start > 0 && char.IsAsciiDigit(deviceName[start - 1]))
        {
            start--;
        }

        return start < end && int.TryParse(deviceName.AsSpan(start, end - start), out int number)
            ? number
            : fallback;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // The event can arrive on another thread; restart the timer on the UI thread.
        _dispatcher.BeginInvoke(new Action(() =>
        {
            _debounce.Stop();
            _debounce.Start();
        }));
    }

    public void Dispose()
    {
        // SystemEvents is static: always unsubscribe or the app cannot exit cleanly.
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _debounce.Stop();
    }
}
