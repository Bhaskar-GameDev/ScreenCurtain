using System;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The "Audio and Notifications" page: shows and switches the microphone, the three
/// "mute the microphone automatically" options and the notification silencing option.
/// </summary>
public sealed class AudioPageViewModel : PageViewModel
{
    private DispatcherTimer? _timer;
    private bool _listening;

    // What was last read from the microphone (reading it asks Windows, so it is done in
    // RefreshMic only, not every time the screen wants a value).
    private bool _micAvailable;
    private string _micName = "";
    private bool? _micMuted;
    private string _micWarning = "";

    private bool _silencerActive;
    private string _silencerDescription = "";

    public AudioPageViewModel(AppServices services)
        : base(services, "Audio and Notifications", "")
    {
        ToggleMicCommand = new RelayCommand(ToggleMic, () => _micAvailable);
    }

    // ------------------------------------------------------------------ microphone status

    public bool IsMicAvailable => _micAvailable;

    public bool IsMicMissing => !_micAvailable;

    /// <summary>Name of the default microphone, or a sentence saying there is none.</summary>
    public string MicName =>
        !_micAvailable ? "No microphone found"
        : string.IsNullOrWhiteSpace(_micName) ? "Default microphone"
        : _micName;

    /// <summary>"Muted", "Live" or "Unknown".</summary>
    public string MicStateText =>
        !_micAvailable || _micMuted is null ? "Unknown"
        : _micMuted == true ? "Muted"
        : "Live";

    // Three flags so the page can color the state text without extra code.
    public bool IsMicStateMuted => _micAvailable && _micMuted == true;

    public bool IsMicStateLive => _micAvailable && _micMuted == false;

    public bool IsMicStateUnknown => !IsMicStateMuted && !IsMicStateLive;

    /// <summary>Text on the button: the opposite of the current state.</summary>
    public string MicButtonText => IsMicStateMuted ? "Unmute now" : "Mute now";

    /// <summary>Shown in the warning color when muting or unmuting did not work. Empty = hidden.</summary>
    public string MicWarning
    {
        get => _micWarning;
        private set => SetProperty(ref _micWarning, value);
    }

    public ICommand ToggleMicCommand { get; }

    // ------------------------------------------------------------------ microphone options

    public bool MuteMicWithCurtain
    {
        get => Settings.Audio.MuteMicWithCurtain;
        set
        {
            if (Settings.Audio.MuteMicWithCurtain == value)
            {
                return; // unchanged: nothing to apply
            }

            Settings.Audio.MuteMicWithCurtain = value;
            Commit(SettingsSection.Audio);
        }
    }

    public bool PanicMutesMic
    {
        get => Settings.Audio.PanicMutesMic;
        set
        {
            if (Settings.Audio.PanicMutesMic == value)
            {
                return;
            }

            Settings.Audio.PanicMutesMic = value;
            Commit(SettingsSection.Audio);
        }
    }

    public bool RestoreMicOnLift
    {
        get => Settings.Audio.RestoreMicOnLift;
        set
        {
            if (Settings.Audio.RestoreMicOnLift == value)
            {
                return;
            }

            Settings.Audio.RestoreMicOnLift = value;
            Commit(SettingsSection.Audio);
        }
    }

    // ------------------------------------------------------------------ notifications

    public bool SilenceWhileArmed
    {
        get => Settings.Notifications.SilenceWhileArmed;
        set
        {
            if (Settings.Notifications.SilenceWhileArmed == value)
            {
                return; // unchanged: do not switch Do Not Disturb off and on again
            }

            Settings.Notifications.SilenceWhileArmed = value;
            Commit(SettingsSection.Notifications);
            RefreshSilencer();
        }
    }

    /// <summary>The service's own explanation of how it silences notifications and what the limits are.</summary>
    public string SilencerDescription => _silencerDescription;

    public bool IsSilencerActive => _silencerActive;

    public string SilencerStatusText
    {
        get
        {
            if (_silencerActive)
            {
                return "Status: notifications are being silenced right now.";
            }

            if (!Settings.Notifications.SilenceWhileArmed)
            {
                return "Status: not silencing (this option is switched off).";
            }

            return IsDisarmed
                ? "Status: not silencing (ScreenCurtain is disarmed)."
                : "Status: not silencing right now.";
        }
    }

    private bool IsDisarmed
    {
        get
        {
            try
            {
                return !Services.Engine.IsArmed;
            }
            catch (Exception)
            {
                return !Settings.Armed;
            }
        }
    }

    // ------------------------------------------------------------------ page life cycle

    protected override void OnActivated()
    {
        MicWarning = "";
        StartListening();
        RefreshMic();
        RefreshSilencer();
        OnPropertyChanged(string.Empty);

        // Another program (or the mute key of a headset) can change the microphone at any time,
        // so look again every two seconds, but only while this page is on screen.
        try
        {
            _timer ??= CreateTimer();
            _timer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not start the refresh timer.", ex);
        }
    }

    protected override void OnDeactivated()
    {
        try
        {
            _timer?.Stop();
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not stop the refresh timer.", ex);
        }

        StopListening();
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        base.OnSettingsChangedElsewhere(section);

        if (IsActive)
        {
            RefreshSilencer();
        }
    }

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => RefreshMic();
        return timer;
    }

    private void StartListening()
    {
        if (_listening)
        {
            return;
        }

        try
        {
            Services.Silencer.IsActiveChanged += OnSilencerChanged;
            Services.Engine.StateChanged += OnEngineStateChanged;
            _listening = true;
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not start watching the notification status.", ex);
        }
    }

    private void StopListening()
    {
        if (!_listening)
        {
            return;
        }

        _listening = false;
        try
        {
            Services.Silencer.IsActiveChanged -= OnSilencerChanged;
            Services.Engine.StateChanged -= OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not stop watching the notification status.", ex);
        }
    }

    private void OnSilencerChanged(object? sender, EventArgs e) => RefreshSilencer();

    /// <summary>The curtain going on or off may have muted or unmuted the microphone; arming changes the silencing.</summary>
    private void OnEngineStateChanged(object? sender, EventArgs e)
    {
        RefreshMic();
        RefreshSilencer();
    }

    // ------------------------------------------------------------------ reading the real state

    /// <summary>Asks Windows for the microphone and its mute state and updates the page when something changed.</summary>
    private void RefreshMic()
    {
        bool available = false;
        string name = "";
        bool? muted = null;

        try
        {
            IMicService mic = Services.Mic;
            available = mic.IsAvailable;
            if (available)
            {
                name = mic.DeviceName ?? "";
                muted = mic.IsMuted;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not read the microphone state.", ex);
            available = false;
            muted = null;
        }

        if (available == _micAvailable && name == _micName && muted == _micMuted)
        {
            return; // nothing changed: do not make the screen redraw every two seconds
        }

        _micAvailable = available;
        _micName = name;
        _micMuted = muted;

        OnPropertyChanged(nameof(IsMicAvailable));
        OnPropertyChanged(nameof(IsMicMissing));
        OnPropertyChanged(nameof(MicName));
        OnPropertyChanged(nameof(MicStateText));
        OnPropertyChanged(nameof(IsMicStateMuted));
        OnPropertyChanged(nameof(IsMicStateLive));
        OnPropertyChanged(nameof(IsMicStateUnknown));
        OnPropertyChanged(nameof(MicButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshSilencer()
    {
        try
        {
            _silencerActive = Services.Silencer.IsActive;
            _silencerDescription = Services.Silencer.Description ?? "";
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not read the notification status.", ex);
            _silencerActive = false;
        }

        OnPropertyChanged(nameof(IsSilencerActive));
        OnPropertyChanged(nameof(SilencerDescription));
        OnPropertyChanged(nameof(SilencerStatusText));
    }

    /// <summary>The "Mute now" / "Unmute now" button.</summary>
    private void ToggleMic()
    {
        // Muted -> unmute. Live or unknown -> mute (the safe direction).
        bool wantMuted = !IsMicStateMuted;
        bool ok = false;

        try
        {
            ok = Services.Mic.SetMuted(wantMuted);
        }
        catch (Exception ex)
        {
            Log.Error("Audio page: could not switch the microphone.", ex);
        }

        MicWarning = ok
            ? ""
            : wantMuted
                ? "The microphone could not be muted. Check it in the Windows sound settings."
                : "The microphone could not be unmuted. Check it in the Windows sound settings.";

        RefreshMic();
    }
}
