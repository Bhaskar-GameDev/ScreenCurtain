using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// Connects the keyboard shortcuts and the mouse side buttons to the curtain actions.
/// It registers the four global hotkeys from the settings, remembers why a hotkey could not
/// be registered, watches the mouse side buttons when they are assigned, and implements
/// "safe reveal" (the key must be held for a moment before the curtain lifts).
/// </summary>
public sealed class InputBindingService : IInputBindingService, IStartable, IDisposable
{
    // Panic is registered first: if two actions were given the same keys, the safety key wins.
    private static readonly TriggerAction[] HotkeyActions =
    {
        TriggerAction.Panic,
        TriggerAction.ToggleCurtain,
        TriggerAction.NextCoverType,
        TriggerAction.SwitchMode
    };

    private static readonly MouseConfig NoMouseButtons = new(TriggerAction.None, TriggerAction.None, false);

    private readonly AppServices _services;
    private readonly Dictionary<TriggerAction, string> _errors = new();

    private Dispatcher? _dispatcher;
    private bool _started;
    private bool _disposed;
    private bool _suspended;
    private string _lastProblemsNotified = "";

    // ----- mouse side buttons -----
    private MouseHookThread? _mouseHook;
    private volatile MouseConfig _mouseConfig = NoMouseButtons; // read by the hook thread
    private bool _mouseHookFailureLogged;
    private bool _button4Down;
    private bool _button5Down;

    // ----- safe reveal (hold to lift) -----
    private DispatcherTimer? _holdTimer;
    private readonly Stopwatch _holdWatch = new();
    private bool _holdActive;
    private bool _holdIsMouse;
    private int _holdCode;          // virtual key code, or the mouse button number (1 or 2)
    private string _holdTrigger = "";

    public InputBindingService(AppServices services)
    {
        _services = services;
    }

    private AppSettings Settings => _services.Settings.Current;

    public event EventHandler? BindingsChanged;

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
            // (System.Windows is not imported here: its own "TriggerAction" class would clash with ours.)
            _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            // Checks about 25 times per second whether the key is still held. Only runs during a hold.
            _holdTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(40)
            };
            _holdTimer.Tick += OnHoldTimerTick;

            _services.Settings.Changed += OnSettingsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up hotkeys and mouse triggers.", ex);
        }

        RegisterHotkeys();
        UpdateMouseHook();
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
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the hotkey settings listener.", ex);
        }

        CancelHold();

        try
        {
            if (_holdTimer is not null)
            {
                _holdTimer.Tick -= OnHoldTimerTick;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the hold timer.", ex);
        }

        StopMouseHook();

        try
        {
            _services.Hotkeys.UnregisterAll();
        }
        catch (Exception ex)
        {
            Log.Error("Could not release the hotkeys.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        try
        {
            if (e.Affects(SettingsSection.Hotkeys))
            {
                RegisterHotkeys();
            }

            if (e.Affects(SettingsSection.Mouse))
            {
                UpdateMouseHook();
            }

            if (e.Affects(SettingsSection.Safety) && !Settings.Safety.SafeReveal)
            {
                // Safe reveal was switched off in the middle of a hold: forget the hold.
                CancelHold();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not apply changed hotkey or mouse settings.", ex);
        }
    }

    // ------------------------------------------------------------------ IInputBindingService

    public string? GetError(TriggerAction action) =>
        _errors.TryGetValue(action, out string? error) ? error : null;

    public bool IsAvailable(HotkeyGesture gesture)
    {
        try
        {
            return _services.Hotkeys.IsAvailable(gesture);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not check whether {gesture} is free.", ex);
            return false;
        }
    }

    public void Suspend()
    {
        if (_suspended || _disposed)
        {
            return;
        }
        _suspended = true;

        CancelHold();

        try
        {
            _services.Hotkeys.UnregisterAll();
        }
        catch (Exception ex)
        {
            Log.Error("Could not release the hotkeys.", ex);
        }

        UpdateMouseHook();
    }

    public void Resume()
    {
        if (!_suspended || _disposed)
        {
            return;
        }
        _suspended = false;

        RegisterHotkeys();
        UpdateMouseHook();
    }

    // ------------------------------------------------------------------ hotkeys

    /// <summary>Releases every hotkey and registers the ones in the settings again.</summary>
    private void RegisterHotkeys()
    {
        if (_disposed || !_started)
        {
            return;
        }

        if (_suspended)
        {
            // The dashboard is recording a new shortcut; Resume() registers from the settings.
            return;
        }

        CancelHold();

        try
        {
            _services.Hotkeys.UnregisterAll();
            _errors.Clear();

            var taken = new Dictionary<HotkeyGesture, TriggerAction>();
            foreach (TriggerAction action in HotkeyActions)
            {
                string text = Settings.Hotkeys.Get(action);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue; // no hotkey wanted for this action: not an error
                }

                if (!HotkeyGesture.TryParse(text, out HotkeyGesture gesture, out string? parseError))
                {
                    _errors[action] = parseError ?? $"\"{text}\" is not a usable key combination.";
                    continue;
                }

                if (taken.TryGetValue(gesture, out TriggerAction other))
                {
                    _errors[action] = $"{gesture} is already used for \"{DisplayName(other)}\".";
                    continue;
                }

                TriggerAction boundAction = action;
                HotkeyGesture boundGesture = gesture;
                if (_services.Hotkeys.TryRegister(gesture, () => OnHotkey(boundAction, boundGesture), out string? registerError))
                {
                    taken[gesture] = action;
                }
                else
                {
                    _errors[action] = registerError ?? $"{gesture} could not be registered.";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not register the hotkeys.", ex);
        }

        foreach (KeyValuePair<TriggerAction, string> problem in _errors)
        {
            Log.Warn($"Hotkey for {problem.Key}: {problem.Value}");
        }

        NotifyProblemsOnce();
        RaiseBindingsChanged();
    }

    /// <summary>Tells the user about hotkey problems, but only once for the same set of problems.</summary>
    private void NotifyProblemsOnce()
    {
        try
        {
            if (_errors.Count == 0)
            {
                _lastProblemsNotified = ""; // so the same problem is reported again if it comes back later
                return;
            }

            List<string> lines = HotkeyActions
                .Where(a => _errors.ContainsKey(a))
                .Select(a => $"{DisplayName(a)}: {_errors[a]}")
                .ToList();

            string signature = string.Join("\n", lines);
            if (signature == _lastProblemsNotified)
            {
                return;
            }
            _lastProblemsNotified = signature;

            string text = lines.Count == 1
                ? lines[0]
                : $"{lines[0]} ({lines.Count - 1} more)";
            _services.Notifier.Notify(
                "Hotkey problem",
                text + " Open the dashboard, page Hotkeys, to pick another key.",
                true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the hotkey warning.", ex);
        }
    }

    private void OnHotkey(TriggerAction action, HotkeyGesture gesture)
    {
        try
        {
            if (_suspended || _disposed)
            {
                return;
            }

            if (action == TriggerAction.ToggleCurtain && MustHoldToLift())
            {
                int virtualKey = KeyInterop.VirtualKeyFromKey(gesture.Key);
                if (virtualKey != 0)
                {
                    BeginHold(isMouse: false, virtualKey, "Hotkey");
                }
                // No usable key code: stay covered rather than lift without the hold.
                return;
            }

            CancelHold(); // any other action (Panic above all) cancels a reveal that is still pending
            _services.Engine.Run(action, "Hotkey");
        }
        catch (Exception ex)
        {
            Log.Error($"The hotkey action {action} failed.", ex);
        }
    }

    private static string DisplayName(TriggerAction action) => action switch
    {
        TriggerAction.ToggleCurtain => "Toggle curtain",
        TriggerAction.NextCoverType => "Switch cover type",
        TriggerAction.SwitchMode => "Switch mode",
        TriggerAction.Panic => "Panic",
        _ => action.ToString()
    };

    private void RaiseBindingsChanged()
    {
        EventHandler? handlers = BindingsChanged;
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
                Log.Error("A hotkey list listener failed.", ex);
            }
        }
    }

    // ------------------------------------------------------------------ safe reveal

    /// <summary>True when lifting the curtain right now needs the key to be held down.</summary>
    private bool MustHoldToLift() => Settings.Safety.SafeReveal && _services.Engine.IsCurtainOn;

    private void BeginHold(bool isMouse, int code, string trigger)
    {
        if (_holdTimer is null)
        {
            return; // cannot time the hold: the curtain stays on
        }

        _holdIsMouse = isMouse;
        _holdCode = code;
        _holdTrigger = trigger;
        _holdActive = true;
        _holdWatch.Restart();
        _holdTimer.Start();
    }

    private void CancelHold()
    {
        _holdActive = false;
        _holdWatch.Reset();
        try
        {
            _holdTimer?.Stop();
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the hold timer.", ex);
        }
    }

    private void OnHoldTimerTick(object? sender, EventArgs e)
    {
        try
        {
            if (!_holdActive || _suspended || _disposed)
            {
                CancelHold();
                return;
            }

            bool stillDown = _holdIsMouse
                ? (_holdCode == InputNative.XBUTTON1 ? _button4Down : _button5Down)
                : (InputNative.GetAsyncKeyState(_holdCode) & 0x8000) != 0;

            if (!stillDown)
            {
                CancelHold(); // let go too early: nothing happens, the curtain stays on
                return;
            }

            if (_holdWatch.Elapsed.TotalSeconds < Settings.Safety.HoldSeconds)
            {
                return;
            }

            string trigger = _holdTrigger;
            CancelHold();

            if (_services.Engine.IsCurtainOn)
            {
                _services.Engine.SetCurtain(false, trigger);
            }
        }
        catch (Exception ex)
        {
            // Fail safe: an error never lifts the curtain.
            Log.Error("The hold-to-reveal check failed.", ex);
            CancelHold();
        }
    }

    // ------------------------------------------------------------------ mouse side buttons

    /// <summary>Installs or removes the mouse hook so that it only exists while a side button is assigned.</summary>
    private void UpdateMouseHook()
    {
        if (!_started)
        {
            return;
        }

        try
        {
            MouseSettings mouse = Settings.Mouse;
            bool wanted = !_disposed
                          && !_suspended
                          && mouse.Enabled
                          && (mouse.Button4Action != TriggerAction.None || mouse.Button5Action != TriggerAction.None);

            if (!wanted)
            {
                StopMouseHook();
                return;
            }

            // The hook thread only ever sees this unchanging snapshot, never the live settings.
            _mouseConfig = new MouseConfig(mouse.Button4Action, mouse.Button5Action, mouse.BlockNormalAction);

            if (_mouseHook is not null)
            {
                return;
            }

            var hook = new MouseHookThread(OnMouseButtonFromHookThread);
            if (hook.Start(out string? error))
            {
                _mouseHook = hook;
                _mouseHookFailureLogged = false;
                Log.Info("Mouse side-button triggers are on.");
            }
            else
            {
                _mouseConfig = NoMouseButtons;
                if (!_mouseHookFailureLogged)
                {
                    _mouseHookFailureLogged = true;
                    Log.Error($"Could not watch the mouse side buttons: {error}");
                    _services.Notifier.Notify(
                        "Mouse buttons",
                        "ScreenCurtain could not watch the mouse side buttons. The hotkeys still work.",
                        true);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the mouse side-button triggers.", ex);
        }
    }

    private void StopMouseHook()
    {
        _mouseConfig = NoMouseButtons;

        MouseHookThread? hook = _mouseHook;
        _mouseHook = null;
        if (hook is not null)
        {
            try
            {
                hook.Stop();
                Log.Info("Mouse side-button triggers are off.");
            }
            catch (Exception ex)
            {
                Log.Error("Could not remove the mouse hook.", ex);
            }
        }

        _button4Down = false;
        _button5Down = false;
        if (_holdActive && _holdIsMouse)
        {
            CancelHold();
        }
    }

    /// <summary>
    /// Called ON THE HOOK THREAD for every side-button press and release. Must return at once:
    /// it only decides whether to swallow the click and hands the real work to the UI thread.
    /// </summary>
    private bool OnMouseButtonFromHookThread(int button, bool down)
    {
        MouseConfig config = _mouseConfig;
        TriggerAction action = button == InputNative.XBUTTON1 ? config.Button4
            : button == InputNative.XBUTTON2 ? config.Button5
            : TriggerAction.None;

        if (action == TriggerAction.None)
        {
            return false; // not one of ours: the button keeps its normal job
        }

        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return false;
        }

        dispatcher.BeginInvoke(new Action(() => OnMouseButton(button, down)));
        return config.Block;
    }

    /// <summary>UI thread: a watched side button went down or up.</summary>
    private void OnMouseButton(int button, bool down)
    {
        try
        {
            if (_disposed || _suspended || _mouseHook is null)
            {
                return;
            }

            bool isButton4 = button == InputNative.XBUTTON1;
            if (isButton4)
            {
                _button4Down = down;
            }
            else
            {
                _button5Down = down;
            }

            if (!down)
            {
                return; // actions run on the press; the release only matters for "hold to reveal"
            }

            MouseSettings mouse = Settings.Mouse;
            if (!mouse.Enabled)
            {
                return;
            }

            TriggerAction action = isButton4 ? mouse.Button4Action : mouse.Button5Action;
            if (action == TriggerAction.None)
            {
                return;
            }

            string trigger = isButton4 ? "Mouse button 4" : "Mouse button 5";

            if (action == TriggerAction.ToggleCurtain && MustHoldToLift())
            {
                BeginHold(isMouse: true, button, trigger);
                return;
            }

            CancelHold();
            _services.Engine.Run(action, trigger);
        }
        catch (Exception ex)
        {
            Log.Error("The mouse button action failed.", ex);
        }
    }

    /// <summary>What the hook thread needs to know; replaced as a whole when the settings change.</summary>
    private sealed record MouseConfig(TriggerAction Button4, TriggerAction Button5, bool Block);

    /// <summary>
    /// Runs the low-level mouse hook on its own small thread. Windows sends EVERY mouse movement
    /// of the whole PC through such a hook and waits for the answer, so it must not live on the
    /// UI thread: a busy dashboard would make the mouse pointer stutter everywhere, and Windows
    /// silently removes hooks that answer too slowly.
    /// </summary>
    private sealed class MouseHookThread
    {
        private readonly Func<int, bool, bool> _onButton;

        // Kept in a field on purpose: Windows calls this delegate for as long as the hook exists,
        // so the garbage collector must never be allowed to remove it.
        private readonly InputNative.LowLevelMouseProc _callback;

        private readonly ManualResetEventSlim _ready = new(false);
        private Thread? _thread;
        private volatile Dispatcher? _loop;
        private volatile bool _stopRequested;
        private volatile bool _errorLogged;
        private IntPtr _hook;
        private string? _startError;

        /// <param name="onButton">
        /// Called on the hook thread with (button number 1 or 2, true = pressed / false = released).
        /// Returns true to swallow the click.
        /// </param>
        public MouseHookThread(Func<int, bool, bool> onButton)
        {
            _onButton = onButton;
            _callback = HookCallback;
        }

        public bool Start(out string? error)
        {
            error = null;
            try
            {
                _thread = new Thread(Run)
                {
                    IsBackground = true, // never keeps the app alive at exit
                    Name = "ScreenCurtain mouse buttons"
                };
                _thread.Start();

                if (!_ready.Wait(TimeSpan.FromSeconds(5)))
                {
                    Stop();
                    error = "The mouse hook did not start in time.";
                    return false;
                }

                if (_loop is null)
                {
                    error = _startError ?? "Windows refused the mouse hook.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Stop();
                error = ex.Message;
                return false;
            }
        }

        public void Stop()
        {
            _stopRequested = true;

            try
            {
                Dispatcher? loop = _loop;
                if (loop is not null && !loop.HasShutdownStarted)
                {
                    // Ends Dispatcher.Run() on the hook thread, which then removes the hook itself.
                    loop.BeginInvokeShutdown(DispatcherPriority.Send);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not stop the mouse hook thread.", ex);
            }

            try
            {
                Thread? thread = _thread;
                if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
                {
                    thread.Join(TimeSpan.FromSeconds(2));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not wait for the mouse hook thread.", ex);
            }
        }

        private void Run()
        {
            try
            {
                IntPtr hook = InputNative.SetWindowsHookEx(
                    InputNative.WH_MOUSE_LL, _callback, InputNative.GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero)
                {
                    _startError = $"Windows error {Marshal.GetLastWin32Error()}.";
                    return;
                }

                _hook = hook;
                _loop = Dispatcher.CurrentDispatcher;
                _ready.Set();

                if (!_stopRequested)
                {
                    // The message loop Windows needs in order to deliver the hook calls to this thread.
                    Dispatcher.Run();
                }
            }
            catch (Exception ex)
            {
                _startError = ex.Message;
                Log.Error("The mouse hook thread failed.", ex);
            }
            finally
            {
                try
                {
                    if (_hook != IntPtr.Zero)
                    {
                        InputNative.UnhookWindowsHookEx(_hook);
                        _hook = IntPtr.Zero;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Could not remove the mouse hook.", ex);
                }

                _ready.Set();
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && lParam != IntPtr.Zero)
                {
                    int message = unchecked((int)wParam.ToInt64());
                    if (message == InputNative.WM_XBUTTONDOWN || message == InputNative.WM_XBUTTONUP)
                    {
                        InputNative.MSLLHOOKSTRUCT data = Marshal.PtrToStructure<InputNative.MSLLHOOKSTRUCT>(lParam);
                        int button = (int)(data.mouseData >> 16); // high word: 1 = XBUTTON1, 2 = XBUTTON2

                        if (_onButton(button, message == InputNative.WM_XBUTTONDOWN))
                        {
                            return new IntPtr(1); // swallowed: no other program sees this click
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // An exception must never escape into Windows. Log the first one only (this runs per mouse event).
                if (!_errorLogged)
                {
                    _errorLogged = true;
                    Log.Error("The mouse hook callback failed.", ex);
                }
            }

            return InputNative.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
    }
}
