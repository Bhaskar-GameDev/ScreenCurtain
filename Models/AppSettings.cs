using System;
using System.Collections.Generic;
using System.Linq;

namespace ScreenCurtain.Models;

// =====================================================================================
//  Everything that is saved to %AppData%\ScreenCurtain\settings.json.
//  Plain data only: no logic besides Normalize(), which repairs hand-edited or old files.
// =====================================================================================

/// <summary>Mode 1 covers the real screen. Mode 2 covers only the mirrored "Share Window".</summary>
public enum CurtainMode
{
    FullCurtain,
    ViewerOnly
}

/// <summary>What viewers see while the curtain is on.</summary>
public enum CoverType
{
    Solid,
    Image,
    Blur,
    Freeze
}

/// <summary>How a cover image is placed on the screen.</summary>
public enum ImageFit
{
    Fit,
    Fill,
    Center
}

public enum MessagePosition
{
    TopLeft, TopCenter, TopRight,
    MiddleLeft, Center, MiddleRight,
    BottomLeft, BottomCenter, BottomRight
}

public enum MaskStyle
{
    Black,
    Blur,
    Image
}

public enum AppTheme
{
    Dark,
    Light
}

/// <summary>Things a hotkey or mouse button can do.</summary>
public enum TriggerAction
{
    None,
    ToggleCurtain,
    NextCoverType,
    SwitchMode,
    Panic
}

public enum AutoRuleKind
{
    /// <summary>Pattern is a program name such as "WhatsApp" or "chrome" (the .exe name without ".exe").</summary>
    Program,
    /// <summary>Pattern is a word or phrase looked for in the window title, such as "Gmail" or "Incognito".</summary>
    TitleKeyword
}

public sealed class AppSettings
{
    public int SettingsVersion { get; set; } = 2;

    /// <summary>Master switch. Disarmed = no automation (auto rules, idle curtain, masks, notification silencing).</summary>
    public bool Armed { get; set; } = true;

    public CurtainMode Mode { get; set; } = CurtainMode.FullCurtain;

    public CoverSettings Cover { get; set; } = new();
    public MonitorSettings Monitors { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public MouseSettings Mouse { get; set; } = new();
    public AutoRuleSettings AutoRules { get; set; } = new();
    public IdleSettings Idle { get; set; } = new();
    public ShareReminderSettings ShareReminder { get; set; } = new();
    public MaskSettings Masks { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public NotificationSettings Notifications { get; set; } = new();
    public SafetySettings Safety { get; set; } = new();
    public ShareWindowSettings ShareWindow { get; set; } = new();
    public GeneralSettings General { get; set; } = new();

    /// <summary>Repairs nulls, out-of-range numbers and old-format values. Safe to call any time.</summary>
    public void Normalize()
    {
        Cover ??= new CoverSettings();
        Monitors ??= new MonitorSettings();
        Hotkeys ??= new HotkeySettings();
        Mouse ??= new MouseSettings();
        AutoRules ??= new AutoRuleSettings();
        Idle ??= new IdleSettings();
        ShareReminder ??= new ShareReminderSettings();
        Masks ??= new MaskSettings();
        Audio ??= new AudioSettings();
        Notifications ??= new NotificationSettings();
        Safety ??= new SafetySettings();
        ShareWindow ??= new ShareWindowSettings();
        General ??= new GeneralSettings();

        // ----- Cover -----
        Cover.Color ??= "#000000";
        Cover.ImagePath ??= "";
        Cover.ImagePresets ??= new List<string>();
        Cover.Message ??= new MessageSettings();
        Cover.Message.Text ??= "";
        Cover.Message.Color ??= "#FFFFFF";
        Cover.ImagePresets.RemoveAll(string.IsNullOrWhiteSpace);

        // Phase 1 files stored one image in ImagePath: move it into the preset list.
        if (!string.IsNullOrWhiteSpace(Cover.ImagePath))
        {
            if (!Cover.ImagePresets.Contains(Cover.ImagePath, StringComparer.OrdinalIgnoreCase))
            {
                Cover.ImagePresets.Insert(0, Cover.ImagePath);
                Cover.ActiveImageIndex = 0;
            }
            Cover.ImagePath = "";
        }

        Cover.ActiveImageIndex = Cover.ImagePresets.Count == 0
            ? 0
            : Math.Clamp(Cover.ActiveImageIndex, 0, Cover.ImagePresets.Count - 1);
        Cover.BlurStrength = Math.Clamp(Cover.BlurStrength, 1, 100);
        Cover.Message.FontSize = Math.Clamp(Cover.Message.FontSize, 8, 300);

        // ----- Monitors -----
        Monitors.SelectedMonitors ??= new List<string>();
        Monitors.MirrorMonitor ??= "";

        // ----- Hotkeys and mouse -----
        Hotkeys.ToggleCurtain ??= "";
        Hotkeys.NextCoverType ??= "";
        Hotkeys.SwitchMode ??= "";
        Hotkeys.Panic ??= "";

        // ----- Automation -----
        AutoRules.Rules ??= new List<AutoRule>();
        AutoRules.Rules.RemoveAll(r => r is null);
        foreach (AutoRule rule in AutoRules.Rules)
        {
            rule.Pattern ??= "";
            if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = Guid.NewGuid().ToString("N");
        }
        AutoRules.LiftDelaySeconds = Math.Clamp(AutoRules.LiftDelaySeconds, 0, 60);
        Idle.Minutes = Math.Clamp(Idle.Minutes, 0.5, 600);

        // ----- Masks -----
        Masks.Regions ??= new List<MaskRegion>();
        Masks.Regions.RemoveAll(m => m is null);
        foreach (MaskRegion mask in Masks.Regions)
        {
            mask.Monitor ??= "";
            mask.ImagePath ??= "";
            if (string.IsNullOrWhiteSpace(mask.Id)) mask.Id = Guid.NewGuid().ToString("N");
            mask.Width = Math.Clamp(mask.Width, 0.005, 1);
            mask.Height = Math.Clamp(mask.Height, 0.005, 1);
            mask.X = Math.Clamp(mask.X, 0, 1 - mask.Width);
            mask.Y = Math.Clamp(mask.Y, 0, 1 - mask.Height);
        }

        // ----- Other -----
        Safety.HoldSeconds = Math.Clamp(Safety.HoldSeconds, 0.3, 5);
        ShareWindow.Width = Math.Clamp(ShareWindow.Width, 320, 7680);
        ShareWindow.Height = Math.Clamp(ShareWindow.Height, 180, 4320);
        ShareWindow.FramesPerSecond = Math.Clamp(ShareWindow.FramesPerSecond, 5, 60);
        General.ActiveProfile ??= "";
    }
}

public sealed class CoverSettings
{
    public CoverType Type { get; set; } = CoverType.Solid;

    /// <summary>Solid cover color, e.g. "#000000".</summary>
    public string Color { get; set; } = "#000000";

    /// <summary>Old (Phase 1) single image. Normalize() moves it into ImagePresets and empties it.</summary>
    public string ImagePath { get; set; } = "";

    /// <summary>Saved cover images (full file paths).</summary>
    public List<string> ImagePresets { get; set; } = new();

    /// <summary>Which entry of ImagePresets is shown.</summary>
    public int ActiveImageIndex { get; set; }

    public ImageFit ImageFit { get; set; } = ImageFit.Fill;

    /// <summary>1 (light) to 100 (very strong).</summary>
    public double BlurStrength { get; set; } = 40;

    public MessageSettings Message { get; set; } = new();

    /// <summary>The image currently selected, or "" when there is none.</summary>
    public string GetActiveImagePath() =>
        ActiveImageIndex >= 0 && ActiveImageIndex < ImagePresets.Count ? ImagePresets[ActiveImageIndex] : "";
}

/// <summary>Optional text on top of any cover, e.g. "Be right back".</summary>
public sealed class MessageSettings
{
    public bool Enabled { get; set; }
    public string Text { get; set; } = "Be right back";
    public double FontSize { get; set; } = 48;
    public string Color { get; set; } = "#FFFFFF";
    public MessagePosition Position { get; set; } = MessagePosition.Center;
}

public sealed class MonitorSettings
{
    /// <summary>True = the Mode 1 curtain covers every monitor.</summary>
    public bool CoverAllMonitors { get; set; } = true;

    /// <summary>Used when CoverAllMonitors is false. Windows device names, e.g. \\.\DISPLAY1.</summary>
    public List<string> SelectedMonitors { get; set; } = new();

    /// <summary>The monitor Mode 2 mirrors. "" = the main monitor.</summary>
    public string MirrorMonitor { get; set; } = "";
}

/// <summary>Key combinations as text ("Ctrl+Shift+F9"). "" = no hotkey for that action.</summary>
public sealed class HotkeySettings
{
    public string ToggleCurtain { get; set; } = "Ctrl+Shift+F9";
    public string NextCoverType { get; set; } = "Ctrl+Shift+F10";
    public string SwitchMode { get; set; } = "Ctrl+Shift+F11";
    public string Panic { get; set; } = "Ctrl+Shift+F12";

    public string Get(TriggerAction action) => action switch
    {
        TriggerAction.ToggleCurtain => ToggleCurtain,
        TriggerAction.NextCoverType => NextCoverType,
        TriggerAction.SwitchMode => SwitchMode,
        TriggerAction.Panic => Panic,
        _ => ""
    };

    public void Set(TriggerAction action, string keys)
    {
        switch (action)
        {
            case TriggerAction.ToggleCurtain: ToggleCurtain = keys; break;
            case TriggerAction.NextCoverType: NextCoverType = keys; break;
            case TriggerAction.SwitchMode: SwitchMode = keys; break;
            case TriggerAction.Panic: Panic = keys; break;
        }
    }
}

/// <summary>Mouse side buttons (the "back" and "forward" thumb buttons) as triggers.</summary>
public sealed class MouseSettings
{
    public bool Enabled { get; set; }
    public TriggerAction Button4Action { get; set; } = TriggerAction.None;
    public TriggerAction Button5Action { get; set; } = TriggerAction.None;

    /// <summary>True = an assigned button no longer does its normal job (browser Back / Forward).</summary>
    public bool BlockNormalAction { get; set; } = true;
}

public sealed class AutoRuleSettings
{
    public bool Enabled { get; set; }
    public List<AutoRule> Rules { get; set; } = new();

    /// <summary>Lift the curtain again when the matching window is no longer in front.</summary>
    public bool LiftWhenLeaving { get; set; } = true;

    public double LiftDelaySeconds { get; set; } = 1.5;
}

public sealed class AutoRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public AutoRuleKind Kind { get; set; } = AutoRuleKind.Program;
    public string Pattern { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class IdleSettings
{
    public bool Enabled { get; set; }
    public double Minutes { get; set; } = 5;
}

public sealed class ShareReminderSettings
{
    public bool Enabled { get; set; } = true;
}

public sealed class MaskSettings
{
    public bool Enabled { get; set; } = true;
    public List<MaskRegion> Regions { get; set; } = new();
}

/// <summary>
/// One permanently covered rectangle. Position and size are fractions (0..1) of the monitor,
/// so a mask stays in place when the resolution changes.
/// </summary>
public sealed class MaskRegion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Windows device name of the monitor, e.g. \\.\DISPLAY1.</summary>
    public string Monitor { get; set; } = "";

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 0.2;
    public double Height { get; set; } = 0.1;
    public MaskStyle Style { get; set; } = MaskStyle.Black;
    public string ImagePath { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class AudioSettings
{
    /// <summary>Mute the default microphone whenever the curtain is on.</summary>
    public bool MuteMicWithCurtain { get; set; }

    /// <summary>The panic key also mutes the microphone.</summary>
    public bool PanicMutesMic { get; set; } = true;

    /// <summary>When the curtain lifts, unmute the microphone if ScreenCurtain was the one that muted it.</summary>
    public bool RestoreMicOnLift { get; set; } = true;
}

public sealed class NotificationSettings
{
    /// <summary>Try to silence Windows notification pop-ups while armed.</summary>
    public bool SilenceWhileArmed { get; set; }
}

public sealed class SafetySettings
{
    /// <summary>Lifting the curtain by hotkey or mouse button needs the key held down.</summary>
    public bool SafeReveal { get; set; }

    public double HoldSeconds { get; set; } = 1.0;
}

/// <summary>The Mode 2 window that is shared in Discord / Meet.</summary>
public sealed class ShareWindowSettings
{
    /// <summary>Size of the mirrored picture in pixels (what viewers receive).</summary>
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;

    /// <summary>True = ignore Width/Height and use the mirrored monitor's own resolution.</summary>
    public bool MatchMonitorSize { get; set; }

    public int FramesPerSecond { get; set; } = 30;

    /// <summary>Show the mouse pointer in the mirror.</summary>
    public bool ShowCursor { get; set; } = true;

    /// <summary>Keep the Share Window behind your other windows (it still updates there).</summary>
    public bool KeepBehindOtherWindows { get; set; } = true;

    /// <summary>
    /// Show a small "Curtain ON" notice on the real screen while the curtain is on in Mode 2
    /// (hidden from screen capture). It also warns that an entire-screen share is not covered.
    /// </summary>
    public bool ShowCurtainNotice { get; set; } = true;
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>Name of the profile last applied, "" if none.</summary>
    public string ActiveProfile { get; set; } = "";

    public bool ActivityLogEnabled { get; set; } = true;
}
