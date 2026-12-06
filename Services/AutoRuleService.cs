using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// "Auto-curtain by app": watches which window is in front. When it belongs to a program on
/// the user's list, or its title contains one of the user's keywords, the curtain drops; when
/// the user leaves that window the curtain lifts again after a short delay (if wanted).
/// The watching only runs while the tool is armed and the feature is switched on.
/// </summary>
public sealed class AutoRuleService : IAutoRuleService, IStartable, IDisposable
{
    private const string FrameHostName = "ApplicationFrameHost";

    private readonly AppServices _services;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;

    // Kept in a field on purpose: Windows calls this delegate for as long as the hook exists,
    // so the garbage collector must never be allowed to remove it.
    private InputNative.WinEventProc? _winEventProc;
    private IntPtr _winEventHook;

    private DispatcherTimer? _titleTimer; // re-checks once per second (browser tabs change the title without a window switch)
    private DispatcherTimer? _liftTimer;  // the "lift after N seconds" delay

    private bool _started;
    private bool _disposed;
    private bool _watching;
    private bool _evaluating;

    private ForegroundWindowInfo? _foreground;
    private AutoRule? _activeMatch;
    private bool _episodeActive;     // a matching window is in front (or was, and the lift delay is still running)
    private bool _holding;           // we asked the engine to hold the curtain down for this episode
    private string _episodePattern = "";

    // Small cache so the once-per-second check does not look up the same program again and again.
    private IntPtr _cachedWindow;
    private uint _cachedProcessId;
    private string _cachedProgramName = "";
    private long _lastOnDemandRefresh;

    public AutoRuleService(AppServices services)
    {
        _services = services;
    }

    private AppSettings Settings => _services.Settings.Current;

    public event EventHandler? Changed;

    public ForegroundWindowInfo? Foreground
    {
        get
        {
            // While the watcher is off nobody keeps this up to date, so look when somebody asks
            // (at most twice per second).
            if (!_watching && !_disposed)
            {
                long now = Environment.TickCount64;
                if (now - _lastOnDemandRefresh >= 500)
                {
                    _lastOnDemandRefresh = now;
                    ReadForeground();
                }
            }

            return _foreground;
        }
    }

    public AutoRule? ActiveMatch => _activeMatch;

    // ------------------------------------------------------------------ life cycle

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

            _titleTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _titleTimer.Tick += OnTitleTimerTick;

            _liftTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
            _liftTimer.Tick += OnLiftTimerTick;

            _winEventProc = OnForegroundEvent;

            _services.Settings.Changed += OnSettingsChanged;
            _services.Engine.StateChanged += OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up the auto rules.", ex);
        }

        UpdateWatcher();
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
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the auto rule listeners.", ex);
        }

        StopWatching("Auto rules stopped");

        try
        {
            if (_titleTimer is not null)
            {
                _titleTimer.Tick -= OnTitleTimerTick;
            }
            if (_liftTimer is not null)
            {
                _liftTimer.Tick -= OnLiftTimerTick;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the auto rule timers.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        try
        {
            if (!e.Affects(SettingsSection.AutoRules) && !e.Affects(SettingsSection.Armed))
            {
                return;
            }

            bool wasWatching = _watching;
            UpdateWatcher();

            if (_watching && wasWatching)
            {
                // Rules were edited (or a profile was applied) while watching: apply them now.
                bool externalWindowInFront = ReadForeground();
                ApplyRules(allowNewEpisode: externalWindowInFront);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not apply changed auto rule settings.", ex);
        }
    }

    private void OnEngineStateChanged(object? sender, EventArgs e)
    {
        try
        {
            UpdateWatcher(); // the armed switch may have changed
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the auto rules after a state change.", ex);
        }
    }

    // ------------------------------------------------------------------ watching on / off

    private void UpdateWatcher()
    {
        if (!_started)
        {
            return;
        }

        bool wanted = !_disposed && _services.Engine.IsArmed && Settings.AutoRules.Enabled;
        if (wanted == _watching)
        {
            return;
        }

        if (wanted)
        {
            StartWatching();
        }
        else
        {
            StopWatching(_services.Engine.IsArmed ? "Auto rules switched off" : "Disarmed");
        }
    }

    private void StartWatching()
    {
        _watching = true;

        try
        {
            if (_winEventProc is not null && _winEventHook == IntPtr.Zero)
            {
                // Out-of-context: Windows queues the notification and delivers it on this (the UI) thread.
                _winEventHook = InputNative.SetWinEventHook(
                    InputNative.EVENT_SYSTEM_FOREGROUND, InputNative.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, _winEventProc, 0, 0, InputNative.WINEVENT_OUTOFCONTEXT);

                if (_winEventHook == IntPtr.Zero)
                {
                    // Not fatal: the once-per-second check still notices window changes.
                    Log.Warn("Windows refused the foreground-window hook; auto rules react within one second instead of at once.");
                }
            }

            _titleTimer?.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Could not start watching the foreground window.", ex);
        }

        Evaluate();
    }

    private void StopWatching(string reason)
    {
        bool wasWatching = _watching;
        _watching = false;

        try
        {
            _titleTimer?.Stop();
            _liftTimer?.Stop();

            if (_winEventHook != IntPtr.Zero)
            {
                InputNative.UnhookWinEvent(_winEventHook);
                _winEventHook = IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop watching the foreground window.", ex);
        }

        bool hadMatch = _activeMatch is not null;
        bool wasHolding = _holding;
        _episodeActive = false;
        _holding = false;
        _activeMatch = null;
        _episodePattern = "";

        if (wasWatching || wasHolding)
        {
            try
            {
                // Let go of the curtain we were holding down (does nothing if we held nothing).
                _services.Engine.SetAutoHold(false, reason);
            }
            catch (Exception ex)
            {
                Log.Error("Could not release the auto rule hold.", ex);
            }
        }

        if (hadMatch)
        {
            RaiseChanged();
        }
    }

    // ------------------------------------------------------------------ looking at the foreground window

    private void OnForegroundEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime)
    {
        try
        {
            if (_watching)
            {
                Evaluate();
            }
        }
        catch (Exception ex)
        {
            Log.Error("The foreground-window notification failed.", ex);
        }
    }

    private void OnTitleTimerTick(object? sender, EventArgs e)
    {
        try
        {
            if (_watching)
            {
                Evaluate();
            }
        }
        catch (Exception ex)
        {
            Log.Error("The auto rule check failed.", ex);
        }
    }

    /// <summary>Looks at the window in front and applies the rules to it.</summary>
    private void Evaluate()
    {
        // Dropping the curtain can make Windows report another foreground change while we are
        // still in here; that nested call is skipped (the once-per-second check catches up).
        if (!_watching || _evaluating)
        {
            return;
        }

        _evaluating = true;
        try
        {
            // One of ScreenCurtain's own windows (or no window at all) in front changes nothing:
            // it neither matches a rule nor counts as "leaving" the matching window.
            if (ReadForeground())
            {
                ApplyRules(allowNewEpisode: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not check the auto rules.", ex);
        }
        finally
        {
            _evaluating = false;
        }
    }

    /// <summary>
    /// Updates <see cref="Foreground"/>. Returns true when another program's window is in front;
    /// false when it is one of ScreenCurtain's own windows or unknown (Foreground then keeps its old value).
    /// </summary>
    private bool ReadForeground()
    {
        try
        {
            IntPtr window = ShellNative.GetForegroundWindow();
            if (window == IntPtr.Zero)
            {
                return false; // happens for a moment while switching windows
            }

            ShellNative.GetWindowThreadProcessId(window, out uint processId);
            if (processId == 0 || processId == _ownProcessId)
            {
                return false;
            }

            string programName;
            if (window == _cachedWindow && processId == _cachedProcessId && _cachedProgramName.Length > 0)
            {
                programName = _cachedProgramName;
            }
            else
            {
                programName = ResolveProgramName(window, processId, null);

                // A Store app's frame can be in front a moment before its content exists; do not
                // remember the frame's own name, so the real app is found on the next check.
                bool unresolvedFrame = string.Equals(programName, FrameHostName, StringComparison.OrdinalIgnoreCase);
                _cachedWindow = unresolvedFrame ? IntPtr.Zero : window;
                _cachedProcessId = processId;
                _cachedProgramName = programName;
            }

            var info = new ForegroundWindowInfo(programName, ShellNative.GetWindowTitle(window));
            if (info != _foreground)
            {
                _foreground = info;
                if (_watching)
                {
                    RaiseChanged();
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the foreground window.", ex);
            return false;
        }
    }

    /// <summary>
    /// The program a window belongs to (the .exe name without ".exe"), or "" when unknown.
    /// Microsoft Store apps all sit inside a shared "ApplicationFrameHost" frame window, so for
    /// those the real app is looked up from the content window inside the frame.
    /// </summary>
    private static string ResolveProgramName(IntPtr window, uint processId, Dictionary<uint, string>? cache)
    {
        string name = GetProcessName(processId, cache);

        if (!string.Equals(name, FrameHostName, StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        try
        {
            IntPtr child = IntPtr.Zero;
            for (int i = 0; i < 64; i++)
            {
                child = ShellNative.FindWindowEx(window, child, null, null);
                if (child == IntPtr.Zero)
                {
                    break;
                }

                ShellNative.GetWindowThreadProcessId(child, out uint childProcessId);
                if (childProcessId != 0 && childProcessId != processId)
                {
                    string childName = GetProcessName(childProcessId, cache);
                    if (childName.Length > 0)
                    {
                        return childName;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not look inside a Store app window.", ex);
        }

        return name;
    }

    private static string GetProcessName(uint processId, Dictionary<uint, string>? cache)
    {
        if (cache is not null && cache.TryGetValue(processId, out string? known))
        {
            return known;
        }

        string name = "";
        try
        {
            using Process process = Process.GetProcessById(unchecked((int)processId));
            name = process.ProcessName ?? "";
        }
        catch
        {
            // The program closed in the meantime, or Windows does not let us look at it: unknown.
            name = "";
        }

        if (cache is not null)
        {
            cache[processId] = name;
        }
        return name;
    }

    // ------------------------------------------------------------------ applying the rules

    /// <summary>
    /// Compares the last known foreground window with the current rules and drops or releases
    /// the curtain accordingly.
    /// </summary>
    /// <param name="allowNewEpisode">
    /// False when ScreenCurtain's own window is in front (the user is editing rules in the
    /// dashboard): an existing match may end, but the curtain must not drop over the dashboard
    /// just because a rule for the previous window was added.
    /// </param>
    private void ApplyRules(bool allowNewEpisode)
    {
        AutoRuleSettings settings = Settings.AutoRules;
        AutoRule? match = FindMatch(settings, _foreground);

        if (match is not null && (_episodeActive || allowNewEpisode))
        {
            _liftTimer?.Stop(); // back on a matching window: cancel a pending lift

            if (!_episodeActive)
            {
                _episodeActive = true;
                _episodePattern = match.Pattern.Trim();
                string detail = $"Auto rule: {_episodePattern}";

                if (settings.LiftWhenLeaving)
                {
                    // Held down only while the window is in front; released again in OnLiftTimerTick.
                    _holding = true;
                    _services.Engine.SetAutoHold(true, detail);
                }
                else
                {
                    // Dropped once and left on until the user lifts it by hand.
                    _holding = false;
                    _services.Engine.SetCurtain(true, detail);
                }
            }

            SetActiveMatch(match);
            return;
        }

        // No rule matches (any more).
        SetActiveMatch(null);

        if (!_episodeActive)
        {
            return;
        }

        if (!_holding)
        {
            _episodeActive = false; // "stay until lifted by hand": nothing to release
            return;
        }

        if (_liftTimer is null)
        {
            ReleaseHold();
            return;
        }

        if (_liftTimer.IsEnabled)
        {
            return; // the delay is already running
        }

        double delay = settings.LiftDelaySeconds;
        if (double.IsNaN(delay) || delay <= 0.01)
        {
            ReleaseHold();
            return;
        }

        _liftTimer.Interval = TimeSpan.FromSeconds(Math.Min(delay, 3600));
        _liftTimer.Start();
    }

    private void OnLiftTimerTick(object? sender, EventArgs e)
    {
        try
        {
            _liftTimer?.Stop();
            if (_watching && _episodeActive && _holding)
            {
                ReleaseHold();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not lift the curtain after leaving a matching window.", ex);
        }
    }

    private void ReleaseHold()
    {
        string pattern = _episodePattern;
        _episodeActive = false;
        _holding = false;
        _episodePattern = "";
        _services.Engine.SetAutoHold(false, pattern.Length > 0 ? $"Left {pattern}" : "Left the matching window");
    }

    private void SetActiveMatch(AutoRule? match)
    {
        if (ReferenceEquals(match, _activeMatch))
        {
            return;
        }

        _activeMatch = match;
        RaiseChanged();
    }

    private static AutoRule? FindMatch(AutoRuleSettings settings, ForegroundWindowInfo? window)
    {
        if (window is null)
        {
            return null;
        }

        foreach (AutoRule rule in settings.Rules)
        {
            if (rule is null || !rule.Enabled || string.IsNullOrWhiteSpace(rule.Pattern))
            {
                continue;
            }

            string pattern = rule.Pattern.Trim();

            if (rule.Kind == AutoRuleKind.Program)
            {
                // "WhatsApp" and "WhatsApp.exe" mean the same thing.
                if (pattern.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    pattern = pattern.Substring(0, pattern.Length - 4).TrimEnd();
                }

                if (pattern.Length == 0 || window.ProgramName.Length == 0)
                {
                    continue;
                }

                if (string.Equals(window.ProgramName, pattern, StringComparison.OrdinalIgnoreCase)
                    || window.ProgramName.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return rule;
                }
            }
            else if (window.Title.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return rule;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ running programs list

    public IReadOnlyList<string> GetRunningProgramNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var processNames = new Dictionary<uint, string>();

            ShellNative.EnumWindowsProc callback = (window, _) =>
            {
                try
                {
                    if (!ShellNative.IsWindowVisible(window) || ShellNative.GetWindowTextLength(window) <= 0)
                    {
                        return true;
                    }

                    // Small helper windows (tool windows) are not apps the user would recognize.
                    if ((NativeMethods.GetWindowStyleEx(window) & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                    {
                        return true;
                    }

                    ShellNative.GetWindowThreadProcessId(window, out uint processId);
                    if (processId == 0 || processId == _ownProcessId)
                    {
                        return true;
                    }

                    string name = ResolveProgramName(window, processId, processNames);
                    if (name.Length > 0 && !string.Equals(name, FrameHostName, StringComparison.OrdinalIgnoreCase))
                    {
                        names.Add(name);
                    }
                }
                catch
                {
                    // Skip a window that cannot be inspected; keep going with the others.
                }

                return true;
            };

            ShellNative.EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback); // the delegate must stay alive until EnumWindows has returned
        }
        catch (Exception ex)
        {
            Log.Error("Could not list the running programs.", ex);
        }

        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ helpers

    private void RaiseChanged()
    {
        EventHandler? handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Error("An auto rule listener failed.", ex);
            }
        }
    }
}
