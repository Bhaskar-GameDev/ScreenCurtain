using System;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// The single source of truth for "is the curtain on?". Hotkeys, the dashboard, the tray,
/// auto rules, the idle timer and the panic key all go through here; the windows that
/// actually cover things listen to <see cref="StateChanged"/>.
/// </summary>
public sealed class CurtainEngine : ICurtainEngine, IStartable
{
    private readonly AppServices _services;

    private bool _manualOn;        // dropped by the user (hotkey, button, panic, idle)
    private bool _autoHold;        // dropped by an auto rule while its window is in front
    private bool _autoSuppressed;  // the user lifted the curtain by hand while a rule still matches
    private bool _wasOn;
    private bool _micMutedByUs;

    public CurtainEngine(AppServices services)
    {
        _services = services;
    }

    private AppSettings Settings => _services.Settings.Current;

    public bool IsCurtainOn => _manualOn || _autoHold;
    public bool IsArmed => Settings.Armed;
    public CurtainMode Mode => Settings.Mode;
    public string LastTrigger { get; private set; } = "";

    public event EventHandler? StateChanged;

    public void Start()
    {
        _services.Settings.Changed += OnSettingsChanged;
    }

    // ------------------------------------------------------------------ curtain

    public void SetCurtain(bool on, string trigger)
    {
        if (on)
        {
            _manualOn = true;
        }
        else
        {
            _manualOn = false;
            if (_autoHold)
            {
                // The user wants to see the screen although a rule matches: stay off until the rule stops matching.
                _autoHold = false;
                _autoSuppressed = true;
            }
        }

        Apply(trigger);
    }

    public void ToggleCurtain(string trigger) => SetCurtain(!IsCurtainOn, trigger);

    public void SetAutoHold(bool hold, string detail)
    {
        if (hold)
        {
            if (_autoSuppressed || !IsArmed)
            {
                return;
            }
            _autoHold = true;
        }
        else
        {
            _autoSuppressed = false;
            _autoHold = false;
        }

        Apply(detail);
    }

    /// <summary>Reacts to an on/off transition: microphone, activity log, notification of listeners.</summary>
    private void Apply(string trigger)
    {
        bool on = IsCurtainOn;
        if (on == _wasOn)
        {
            return;
        }

        _wasOn = on;
        LastTrigger = trigger;

        try
        {
            if (on)
            {
                if (Settings.Audio.MuteMicWithCurtain)
                {
                    MuteMic();
                }
            }
            else if (_micMutedByUs)
            {
                if (Settings.Audio.RestoreMicOnLift)
                {
                    _services.Mic.SetMuted(false);
                }
                _micMutedByUs = false;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Microphone handling failed.", ex);
        }

        Log.Info($"Curtain {(on ? "ON" : "OFF")} ({trigger}).");
        LogActivity(on ? "Curtain on" : "Curtain off", trigger);
        RaiseStateChanged();
    }

    private void MuteMic()
    {
        IMicService mic = _services.Mic;
        if (!mic.IsAvailable)
        {
            return;
        }

        bool wasMuted = mic.IsMuted == true;
        if (!wasMuted && mic.SetMuted(true))
        {
            _micMutedByUs = true; // only un-mute later what we muted ourselves
        }
    }

    public void Panic(string trigger)
    {
        // Mute first: it is instant, and the curtain follows within the same moment.
        try
        {
            if (Settings.Audio.PanicMutesMic)
            {
                MuteMic();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Panic: microphone mute failed.", ex);
        }

        SetCurtain(true, trigger);
    }

    // ------------------------------------------------------------------ mode and armed

    public void SetMode(CurtainMode mode, string trigger)
    {
        if (Settings.Mode == mode)
        {
            return;
        }

        Settings.Mode = mode;
        LogActivity(mode == CurtainMode.FullCurtain ? "Mode 1: Full Curtain" : "Mode 2: Viewer-Only Curtain", trigger);
        _services.Settings.NotifyChanged(SettingsSection.Mode, this);
        RaiseStateChanged();
    }

    public void SwitchMode(string trigger) =>
        SetMode(Mode == CurtainMode.FullCurtain ? CurtainMode.ViewerOnly : CurtainMode.FullCurtain, trigger);

    public void SetArmed(bool armed, string trigger)
    {
        if (Settings.Armed == armed)
        {
            return;
        }

        Settings.Armed = armed;
        LogActivity(armed ? "Armed" : "Disarmed", trigger);
        _services.Settings.NotifyChanged(SettingsSection.Armed, this);

        if (!armed)
        {
            ReleaseAutoHold("Disarmed");
        }

        RaiseStateChanged();
    }

    private void ReleaseAutoHold(string trigger)
    {
        _autoSuppressed = false;
        if (_autoHold)
        {
            _autoHold = false;
            Apply(trigger);
        }
    }

    // ------------------------------------------------------------------ cover

    public void NextCoverType(string trigger)
    {
        CoverSettings cover = Settings.Cover;
        bool hasImage = cover.ImagePresets.Count > 0;

        cover.Type = cover.Type switch
        {
            CoverType.Solid => hasImage ? CoverType.Image : CoverType.Blur,
            CoverType.Image => CoverType.Blur,
            CoverType.Blur => CoverType.Freeze,
            _ => CoverType.Solid
        };

        _services.Settings.NotifyChanged(SettingsSection.Cover, this);
    }

    public void NextImagePreset()
    {
        CoverSettings cover = Settings.Cover;
        if (cover.ImagePresets.Count == 0)
        {
            return;
        }

        cover.ActiveImageIndex = (cover.ActiveImageIndex + 1) % cover.ImagePresets.Count;
        _services.Settings.NotifyChanged(SettingsSection.Cover, this);
    }

    public void Run(TriggerAction action, string trigger)
    {
        switch (action)
        {
            case TriggerAction.ToggleCurtain: ToggleCurtain(trigger); break;
            case TriggerAction.NextCoverType: NextCoverType(trigger); break;
            case TriggerAction.SwitchMode: SwitchMode(trigger); break;
            case TriggerAction.Panic: Panic(trigger); break;
        }
    }

    // ------------------------------------------------------------------ helpers

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, this))
        {
            return;
        }

        // A profile, a reset or the dashboard changed the mode or the armed switch directly.
        if (e.Section is SettingsSection.All or SettingsSection.Armed or SettingsSection.Mode)
        {
            if (!IsArmed)
            {
                ReleaseAutoHold("Disarmed");
            }
            RaiseStateChanged();
        }
    }

    private void LogActivity(string eventText, string trigger)
    {
        try
        {
            if (Settings.General.ActivityLogEnabled)
            {
                _services.Activity.Add(eventText, trigger);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not write the activity log.", ex);
        }
    }

    private void RaiseStateChanged()
    {
        EventHandler? handlers = StateChanged;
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
                Log.Error("A curtain state listener failed.", ex);
            }
        }
    }
}
