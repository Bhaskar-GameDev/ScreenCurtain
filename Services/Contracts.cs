using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

// =====================================================================================
//  The contracts between the parts of the app. Parts talk to each other ONLY through
//  these interfaces (found via AppServices), never through each other's classes.
//  Everything here is used on the UI thread unless a member says otherwise.
// =====================================================================================

/// <summary>A part that needs wiring up after every service exists. App calls Start() once.</summary>
public interface IStartable
{
    void Start();
}

// ---------------------------------------------------------------------------- settings

public enum SettingsSection
{
    All,
    Armed,
    Mode,
    Cover,
    Monitors,
    Hotkeys,
    Mouse,
    AutoRules,
    Idle,
    ShareReminder,
    Masks,
    Audio,
    Notifications,
    Safety,
    ShareWindow,
    General
}

public sealed class SettingsChangedEventArgs : EventArgs
{
    public SettingsChangedEventArgs(SettingsSection section, object? source)
    {
        Section = section;
        Source = source;
    }

    /// <summary>Which part changed. All = everything may have changed (profile applied, reset, reload).</summary>
    public SettingsSection Section { get; }

    /// <summary>The object that made the change (so it can ignore its own notification), or null.</summary>
    public object? Source { get; }

    /// <summary>True when this change affects <paramref name="section"/> (i.e. it is that section or All).</summary>
    public bool Affects(SettingsSection section) => Section == SettingsSection.All || Section == section;
}

/// <summary>
/// The live settings. To change a setting: modify <see cref="Current"/>, then call
/// <see cref="NotifyChanged"/>. That tells every part to re-apply and saves the file shortly after.
/// IMPORTANT: never keep a reference to Current or its sub-objects in a field; always read
/// through store.Current again, because Replace() swaps the whole object (profiles, reset).
/// </summary>
public interface ISettingsStore
{
    AppSettings Current { get; }

    /// <summary>%AppData%\ScreenCurtain</summary>
    string FolderPath { get; }

    event EventHandler<SettingsChangedEventArgs>? Changed;

    void NotifyChanged(SettingsSection section, object? source = null);

    /// <summary>Swaps in a complete new settings object (raises Changed with section All).</summary>
    void Replace(AppSettings settings, object? source = null);

    /// <summary>Writes the file immediately (normally saving happens by itself after a short delay).</summary>
    void SaveNow();
}

// ---------------------------------------------------------------------------- engine

/// <summary>The one place that knows whether the curtain is on, and that turns it on or off.</summary>
public interface ICurtainEngine
{
    bool IsCurtainOn { get; }
    bool IsArmed { get; }
    CurtainMode Mode { get; }

    /// <summary>Why the curtain last went on or off, e.g. "Hotkey", "Auto rule: WhatsApp".</summary>
    string LastTrigger { get; }

    /// <summary>Raised after the curtain, the mode or the armed switch changed.</summary>
    event EventHandler? StateChanged;

    /// <summary>Manual on/off (hotkey, button, tray, panic, idle). A manual "off" also overrides an auto rule.</summary>
    void SetCurtain(bool on, string trigger);

    void ToggleCurtain(string trigger);

    /// <summary>Used by the auto-rule service only: hold the curtain down while a matching window is in front.</summary>
    void SetAutoHold(bool hold, string detail);

    void SetMode(CurtainMode mode, string trigger);
    void SwitchMode(string trigger);
    void SetArmed(bool armed, string trigger);

    /// <summary>Steps Solid -> Image -> Blur -> Freeze (Image is skipped when no image is saved).</summary>
    void NextCoverType(string trigger);

    /// <summary>Shows the next saved cover image.</summary>
    void NextImagePreset();

    /// <summary>Drops the curtain and mutes the microphone together.</summary>
    void Panic(string trigger);

    /// <summary>Runs one of the hotkey / mouse-button actions.</summary>
    void Run(TriggerAction action, string trigger);
}

// ---------------------------------------------------------------------------- user messages

/// <summary>Short pop-up messages near the clock (implemented by the tray icon).</summary>
public interface IUserNotifier
{
    void Notify(string title, string text, bool isWarning = false);
}

// ---------------------------------------------------------------------------- screen capture

public interface IScreenCaptureService
{
    /// <summary>The live picture of the mirrored monitor (updated in place), or null when not mirroring.</summary>
    ImageSource? MirrorSource { get; }

    /// <summary>Raised when MirrorSource became a different object (start, stop, size change).</summary>
    event EventHandler? MirrorSourceChanged;

    bool IsMirroring { get; }

    /// <summary>The monitor being mirrored, or null.</summary>
    MonitorInfo? MirroredMonitor { get; }

    /// <summary>"Windows.Graphics.Capture" or "GDI" (the fallback), for display.</summary>
    string BackendName { get; }

    void StartMirror(MonitorInfo monitor);
    void StopMirror();

    /// <summary>True = keep showing the last frame (the "Freeze" cover).</summary>
    bool FreezeFrames { get; set; }

    /// <summary>One screenshot of a monitor (frozen, usable on any thread), or null if it failed.</summary>
    BitmapSource? CaptureSnapshot(MonitorInfo monitor);
}

/// <summary>The Mode 2 "Share Window".</summary>
public interface IShareWindowPresenter
{
    bool IsOpen { get; }
    event EventHandler? IsOpenChanged;

    /// <summary>Brings the Share Window to the front so the user can find it (no-op when closed).</summary>
    void BringToFront();
}

// ---------------------------------------------------------------------------- input

public interface IInputBindingService
{
    /// <summary>Null when the action's hotkey is registered (or empty); otherwise a readable reason.</summary>
    string? GetError(TriggerAction action);

    /// <summary>Raised after hotkeys were (re)registered.</summary>
    event EventHandler? BindingsChanged;

    /// <summary>
    /// False when another program already owns this combination.
    /// Combinations currently registered by ScreenCurtain itself count as available.
    /// </summary>
    bool IsAvailable(HotkeyGesture gesture);

    /// <summary>Turns all hotkeys and mouse triggers off while the dashboard records a new shortcut.</summary>
    void Suspend();

    /// <summary>Turns them back on (re-reads the settings).</summary>
    void Resume();
}

// ---------------------------------------------------------------------------- automation

public sealed record ForegroundWindowInfo(string ProgramName, string Title);

public interface IAutoRuleService
{
    /// <summary>The window currently in front, or null if unknown.</summary>
    ForegroundWindowInfo? Foreground { get; }

    /// <summary>The rule that currently matches, or null.</summary>
    AutoRule? ActiveMatch { get; }

    /// <summary>Raised when Foreground or ActiveMatch changed.</summary>
    event EventHandler? Changed;

    /// <summary>Program names of the windows open right now (for an "add from running apps" list).</summary>
    IReadOnlyList<string> GetRunningProgramNames();
}

// ---------------------------------------------------------------------------- audio, notifications, desktop

public interface IMicService
{
    /// <summary>False when the PC has no microphone or it cannot be controlled.</summary>
    bool IsAvailable { get; }

    /// <summary>Name of the default microphone, or "" when there is none.</summary>
    string DeviceName { get; }

    /// <summary>Current mute state, or null if unknown.</summary>
    bool? IsMuted { get; }

    /// <summary>Returns true when the microphone is now in the requested state.</summary>
    bool SetMuted(bool muted);
}

public interface INotificationSilencer
{
    /// <summary>True while ScreenCurtain is currently silencing notifications.</summary>
    bool IsActive { get; }

    /// <summary>Plain-language explanation of what method is used and its limits (shown in the dashboard).</summary>
    string Description { get; }

    event EventHandler? IsActiveChanged;
}

public interface IDesktopService
{
    bool AreDesktopIconsVisible();
    bool SetDesktopIconsVisible(bool visible);
    bool IsTaskbarAutoHide();
    bool SetTaskbarAutoHide(bool autoHide);
}

public interface IStartupService
{
    /// <summary>True when Windows is set to start ScreenCurtain at sign-in.</summary>
    bool IsEnabled();

    bool SetEnabled(bool enabled);
}

// ---------------------------------------------------------------------------- activity log and profiles

public sealed record ActivityEntry(DateTime Time, string Event, string Trigger);

public interface IActivityLog
{
    /// <summary>Newest first. Bind lists directly to this.</summary>
    ObservableCollection<ActivityEntry> Entries { get; }

    void Add(string eventText, string trigger);
    void Clear();
}

public interface IProfileService
{
    IReadOnlyList<string> GetNames();
    event EventHandler? ProfilesChanged;

    /// <summary>Saves the whole current configuration under a name (overwrites an existing profile).</summary>
    bool Save(string name, out string? error);

    /// <summary>Makes a saved profile the current configuration.</summary>
    bool Apply(string name, out string? error);

    bool Delete(string name, out string? error);
    bool Export(string name, string filePath, out string? error);

    /// <summary>Adds a profile from an exported file. Returns its name in <paramref name="name"/>.</summary>
    bool Import(string filePath, out string? name, out string? error);
}

// ---------------------------------------------------------------------------- dashboard

public interface IDashboardHost
{
    bool IsVisible { get; }

    /// <summary>Opens (or brings to the front) the dashboard window.</summary>
    void Show();
}

// ---------------------------------------------------------------------------- the service container

/// <summary>
/// Holds every service. App fills it in at start-up, in two steps: first all objects are
/// constructed (constructors must only store references), then Start() is called on each
/// IStartable. So: do not use other services inside a constructor; do it in Start() or later.
/// </summary>
public sealed class AppServices
{
    private readonly Dictionary<Type, object> _shared = new();

    public ISettingsStore Settings { get; set; } = null!;
    public MonitorService Monitors { get; set; } = null!;
    public HotkeyService Hotkeys { get; set; } = null!;
    public ICurtainEngine Engine { get; set; } = null!;
    public IUserNotifier Notifier { get; set; } = null!;
    public IScreenCaptureService Capture { get; set; } = null!;
    public IShareWindowPresenter ShareWindow { get; set; } = null!;
    public IInputBindingService Input { get; set; } = null!;
    public IAutoRuleService AutoRules { get; set; } = null!;
    public IMicService Mic { get; set; } = null!;
    public INotificationSilencer Silencer { get; set; } = null!;
    public IDesktopService Desktop { get; set; } = null!;
    public IStartupService Startup { get; set; } = null!;
    public IActivityLog Activity { get; set; } = null!;
    public IProfileService Profiles { get; set; } = null!;
    public IDashboardHost Dashboard { get; set; } = null!;

    /// <summary>Asks the app to exit (set by App).</summary>
    public Action RequestExit { get; set; } = () => { };

    /// <summary>
    /// One shared instance of a helper type, created on first use. For objects that several
    /// classes of the same feature need to share (for example the cover view model).
    /// </summary>
    public T GetOrCreate<T>(Func<T> factory) where T : class
    {
        if (_shared.TryGetValue(typeof(T), out object? existing))
        {
            return (T)existing;
        }

        T created = factory();
        _shared[typeof(T)] = created;
        return created;
    }
}
