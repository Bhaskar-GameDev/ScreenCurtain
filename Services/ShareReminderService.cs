using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// "Share reminder": while ScreenCurtain is disarmed, looks every 15 seconds whether Discord is
/// running or a browser window shows Google Meet, and reminds the user once to arm the tool.
/// The reminder comes again only after Discord / Meet were closed, or after arming and disarming.
/// </summary>
public sealed class ShareReminderService : IStartable, IDisposable
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

    private static readonly HashSet<string> DiscordProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Discord", "DiscordPTB", "DiscordCanary"
    };

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "chromium",
        "arc", "iexplore", "waterfox", "librewolf", "thorium", "zen"
    };

    private static readonly string[] MeetTitleMarkers = { "Meet -", "Meet –", "Google Meet" };

    private readonly AppServices _services;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private DispatcherTimer? _timer;
    private bool _started;
    private bool _disposed;
    private bool _reminded; // already reminded for the current "Discord / Meet is open" period

    public ShareReminderService(AppServices services)
    {
        _services = services;
    }

    private AppSettings Settings => _services.Settings.Current;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;

        try
        {
            Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = FirstCheckDelay
            };
            _timer.Tick += OnTick;

            _services.Settings.Changed += OnSettingsChanged;
            _services.Engine.StateChanged += OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up the share reminder.", ex);
        }

        UpdateTimer();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Engine.StateChanged -= OnEngineStateChanged;

            if (_timer is not null)
            {
                _timer.Stop();
                _timer.Tick -= OnTick;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the share reminder.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.ShareReminder) || e.Affects(SettingsSection.Armed))
        {
            UpdateTimer();
        }
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => UpdateTimer();

    /// <summary>Runs the timer only while the reminder is switched on and the tool is disarmed.</summary>
    private void UpdateTimer()
    {
        try
        {
            if (_timer is null)
            {
                return;
            }

            bool wanted = !_disposed && Settings.ShareReminder.Enabled && !_services.Engine.IsArmed;
            if (wanted == _timer.IsEnabled)
            {
                return;
            }

            _reminded = false; // switched off, armed, or freshly started: begin a new period

            if (wanted)
            {
                _timer.Interval = FirstCheckDelay; // look soon after disarming / start-up, then every 15 seconds
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the share reminder timer.", ex);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            if (_timer is not null && _timer.Interval != CheckInterval)
            {
                _timer.Interval = CheckInterval;
            }

            if (!Settings.ShareReminder.Enabled || _services.Engine.IsArmed)
            {
                UpdateTimer();
                return;
            }

            string? app = DetectSharingApp();
            if (app is null)
            {
                _reminded = false;
                return;
            }

            if (_reminded)
            {
                return;
            }
            _reminded = true;

            _services.Notifier.Notify(
                "Sharing soon?",
                $"{app} is open and ScreenCurtain is disarmed. Open the dashboard to arm it.");
        }
        catch (Exception ex)
        {
            Log.Error("The share reminder check failed.", ex);
        }
    }

    /// <summary>"Discord", "Google Meet", or null when neither was found.</summary>
    private string? DetectSharingApp()
    {
        bool discordRunning = false;
        var browserProcessIds = new HashSet<uint>();

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex)
        {
            Log.Error("Could not list the running programs.", ex);
            return null;
        }

        foreach (Process process in processes)
        {
            try
            {
                string name = process.ProcessName;
                if (DiscordProcessNames.Contains(name))
                {
                    discordRunning = true;
                }
                else if (BrowserProcessNames.Contains(name))
                {
                    browserProcessIds.Add(unchecked((uint)process.Id));
                }
            }
            catch
            {
                // The program ended while we were looking, or it is protected: skip it.
            }
            finally
            {
                process.Dispose();
            }
        }

        if (discordRunning)
        {
            return "Discord";
        }

        return browserProcessIds.Count > 0 && IsMeetWindowOpen(browserProcessIds) ? "Google Meet" : null;
    }

    /// <summary>
    /// True when a visible browser window has Google Meet in its title. A browser only puts the
    /// tab that is currently selected into the window title, so Meet in a background tab is not seen.
    /// </summary>
    private bool IsMeetWindowOpen(HashSet<uint> browserProcessIds)
    {
        bool found = false;

        try
        {
            ShellNative.EnumWindowsProc callback = (window, _) =>
            {
                try
                {
                    if (!ShellNative.IsWindowVisible(window))
                    {
                        return true;
                    }

                    ShellNative.GetWindowThreadProcessId(window, out uint processId);
                    if (processId == _ownProcessId || !browserProcessIds.Contains(processId))
                    {
                        return true;
                    }

                    string title = ShellNative.GetWindowTitle(window);
                    foreach (string marker in MeetTitleMarkers)
                    {
                        if (title.Contains(marker, StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            return false; // stop looking
                        }
                    }
                }
                catch
                {
                    // Skip a window that cannot be inspected.
                }

                return true;
            };

            ShellNative.EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback); // the delegate must stay alive until EnumWindows has returned
        }
        catch (Exception ex)
        {
            Log.Error("Could not look for a Google Meet window.", ex);
        }

        return found;
    }
}
