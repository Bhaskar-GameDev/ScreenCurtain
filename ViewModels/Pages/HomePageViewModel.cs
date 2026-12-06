using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The Home page: shows whether the curtain is on, and holds the controls used most often
/// (the big toggle button, mode, cover type, profile) plus a few status lines.
/// </summary>
public sealed class HomePageViewModel : PageViewModel
{
    /// <summary>Written to the activity log as the reason when something is changed from this page.</summary>
    private const string TriggerName = "Dashboard";

    private static readonly TriggerAction[] HotkeyActions =
    {
        TriggerAction.ToggleCurtain,
        TriggerAction.NextCoverType,
        TriggerAction.SwitchMode,
        TriggerAction.Panic
    };

    private bool _subscribed;
    private bool _rebuildingProfiles;
    private string _profileMessage = "";

    public HomePageViewModel(AppServices services)
        : base(services, "Home", "")
    {
        ToggleCommand = new RelayCommand(ToggleCurtain);
        ShowShareWindowCommand = new RelayCommand(ShowShareWindow);

        // Only listening here: the services are not started yet, so nothing is read from them.
        Subscribe();
    }

    // ------------------------------------------------------------------ status

    public bool IsCurtainOn => PageGuard.Read(() => Services.Engine.IsCurtainOn, false, "the curtain state");

    /// <summary>One sentence about what the current state means for the viewers.</summary>
    public string StatusHint
    {
        get
        {
            bool on = IsCurtainOn;
            if (IsMode2)
            {
                return on
                    ? "Only viewers of the Share Window see the cover. If you shared your entire screen instead, viewers still see everything: switch to Mode 1."
                    : "Viewers of the Share Window see your screen.";
            }

            return on
                ? "Your screen is covered, for you and for viewers."
                : "Viewers can see everything on your screen.";
        }
    }

    /// <summary>Why the curtain last went on or off ("" until that happened once).</summary>
    public string StatusDetail
    {
        get
        {
            string trigger = PageGuard.Read(() => Services.Engine.LastTrigger, "", "the last trigger") ?? "";
            return string.IsNullOrWhiteSpace(trigger) ? "" : "Last change: " + trigger;
        }
    }

    public string ToggleLabel => IsCurtainOn ? "Lift curtain" : "Drop curtain";

    public RelayCommand ToggleCommand { get; }

    /// <summary>The auto rule that matches the window in front right now, as a sentence ("" when none).</summary>
    public string ActiveRuleText
    {
        get
        {
            AutoRule? rule = PageGuard.Read(() => Services.AutoRules.ActiveMatch, null, "the matching auto rule");
            if (rule is null)
            {
                return "";
            }

            return rule.Kind == AutoRuleKind.Program
                ? $"Auto rule matching right now: the program \"{rule.Pattern}\"."
                : $"Auto rule matching right now: a window title with \"{rule.Pattern}\".";
        }
    }

    // ------------------------------------------------------------------ mode and cover

    public CurtainMode Mode
    {
        get => PageGuard.Read(() => Services.Engine.Mode, Settings.Mode, "the mode");
        set
        {
            if (value == Mode)
            {
                return;
            }

            // The engine saves the mode and tells everybody (this page hears it through StateChanged).
            PageGuard.Run(() => Services.Engine.SetMode(value, TriggerName), "switch the mode");
        }
    }

    public bool IsMode2 => Mode == CurtainMode.ViewerOnly;

    public string ModeHint => IsMode2
        ? "Mode 2 mirrors one monitor into the Share Window. It only works when you share THAT WINDOW (Discord: Applications tab > ScreenCurtain Share Window). Sharing your entire screen? Use Mode 1."
        : "Mode 1 covers your real screen with a full-screen curtain. You see the cover too. Use it when you share your ENTIRE SCREEN.";

    public CoverType CoverType
    {
        get => Settings.Cover.Type;
        set
        {
            if (Settings.Cover.Type == value)
            {
                return;
            }

            Settings.Cover.Type = value;
            Commit(SettingsSection.Cover);
            OnPropertyChanged(nameof(CoverHint));
        }
    }

    /// <summary>A short note when the chosen cover needs something else first ("" otherwise).</summary>
    public string CoverHint
    {
        get
        {
            CoverSettings cover = Settings.Cover;
            if (cover.Type == CoverType.Image && cover.ImagePresets.Count == 0)
            {
                return "No image is saved yet. Add one on the Cover page.";
            }

            if (cover.Type == CoverType.Freeze && !IsMode2)
            {
                return "Freeze is meant for Mode 2: viewers keep seeing the last picture.";
            }

            return "";
        }
    }

    // ------------------------------------------------------------------ profiles

    public ObservableCollection<string> ProfileNames { get; } = new();

    public bool HasProfiles => ProfileNames.Count > 0;

    /// <summary>The profile applied last. Choosing another one in the list applies it at once.</summary>
    public string? SelectedProfile
    {
        get
        {
            string active = Settings.General.ActiveProfile ?? "";
            return ProfileNames.FirstOrDefault(n => string.Equals(n, active, StringComparison.OrdinalIgnoreCase));
        }
        set
        {
            // The list clears its selection while it is being refilled: that is not a choice by the user.
            if (_rebuildingProfiles || string.IsNullOrEmpty(value))
            {
                return;
            }

            if (string.Equals(value, Settings.General.ActiveProfile, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ApplyProfile(value);
        }
    }

    /// <summary>Why a profile could not be applied ("" when all is well).</summary>
    public string ProfileMessage
    {
        get => _profileMessage;
        private set => SetProperty(ref _profileMessage, value);
    }

    private void ApplyProfile(string name)
    {
        try
        {
            if (Services.Profiles.Apply(name, out string? error))
            {
                ProfileMessage = "";

                // Applying replaces all settings; make sure the new settings remember which profile they came from.
                if (!string.Equals(Settings.General.ActiveProfile, name, StringComparison.OrdinalIgnoreCase))
                {
                    Settings.General.ActiveProfile = name;
                    Services.Settings.NotifyChanged(SettingsSection.General, this);
                }
            }
            else
            {
                ProfileMessage = string.IsNullOrWhiteSpace(error)
                    ? $"The profile \"{name}\" could not be applied."
                    : error;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not apply the profile \"{name}\".", ex);
            ProfileMessage = $"The profile \"{name}\" could not be applied.";
        }

        Refresh(includeProfiles: true);
    }

    // ------------------------------------------------------------------ Mode 2 help

    public bool IsShareWindowOpen => PageGuard.Read(() => Services.ShareWindow.IsOpen, false, "the Share Window state");

    public string ShareWindowStatus => IsShareWindowOpen
        ? "The Share Window is open."
        : "The Share Window is not open at the moment.";

    public string CaptureMethodText
    {
        get
        {
            string name = PageGuard.Read(() => Services.Capture.BackendName, "", "the capture method") ?? "";
            return string.IsNullOrWhiteSpace(name) ? "" : "Screen capture method: " + name;
        }
    }

    public RelayCommand ShowShareWindowCommand { get; }

    private void ShowShareWindow()
    {
        PageGuard.Run(() => Services.ShareWindow.BringToFront(), "show the Share Window");
    }

    // ------------------------------------------------------------------ hotkey summary

    public ObservableCollection<HomeHotkeyItem> Hotkeys { get; } = new();

    // ------------------------------------------------------------------ actions and refreshing

    private void ToggleCurtain()
    {
        PageGuard.Run(() => Services.Engine.ToggleCurtain(TriggerName), "toggle the curtain");
    }

    protected override void OnActivated()
    {
        Subscribe();
        Refresh(includeProfiles: true);
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        // The profile list is read from disk, so it is only looked at again when it can have changed
        // (not on every step of a slider on another page).
        Refresh(includeProfiles: section == SettingsSection.All || section == SettingsSection.General);
    }

    /// <summary>
    /// Starts listening to the services this page shows. Safe to call more than once
    /// (it is tried again when the page opens, in case a service was not there yet).
    /// </summary>
    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        try
        {
            Services.Engine.StateChanged -= OnSomethingChanged;
            Services.Engine.StateChanged += OnSomethingChanged;

            Services.Input.BindingsChanged -= OnSomethingChanged;
            Services.Input.BindingsChanged += OnSomethingChanged;

            Services.ShareWindow.IsOpenChanged -= OnSomethingChanged;
            Services.ShareWindow.IsOpenChanged += OnSomethingChanged;

            Services.Profiles.ProfilesChanged -= OnProfilesChanged;
            Services.Profiles.ProfilesChanged += OnProfilesChanged;

            Services.AutoRules.Changed -= OnAutoRulesChanged;
            Services.AutoRules.Changed += OnAutoRulesChanged;

            _subscribed = true;
        }
        catch (Exception ex)
        {
            Log.Warn("Home page: could not listen to all services yet (" + ex.Message + ").");
        }
    }

    private void OnSomethingChanged(object? sender, EventArgs e)
    {
        Refresh(includeProfiles: false);
    }

    private void OnProfilesChanged(object? sender, EventArgs e)
    {
        Refresh(includeProfiles: true);
    }

    private void OnAutoRulesChanged(object? sender, EventArgs e)
    {
        // This fires every time another window comes to the front: refresh only the one line it affects.
        PageGuard.Run(() => OnPropertyChanged(nameof(ActiveRuleText)), "refresh the auto rule line");
    }

    /// <summary>Re-reads what the page shows (the list of saved profiles only when asked to).</summary>
    private void Refresh(bool includeProfiles)
    {
        try
        {
            if (includeProfiles)
            {
                RefreshProfiles();
            }

            RefreshHotkeys();
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("Could not refresh the Home page.", ex);
        }
    }

    private void RefreshProfiles()
    {
        IReadOnlyList<string> names =
            PageGuard.Read(() => Services.Profiles.GetNames(), Array.Empty<string>(), "the profile names")
            ?? Array.Empty<string>();

        if (names.SequenceEqual(ProfileNames))
        {
            return; // unchanged: leave the list (and its selection) alone
        }

        _rebuildingProfiles = true;
        try
        {
            ProfileNames.Clear();
            foreach (string name in names)
            {
                ProfileNames.Add(name);
            }
        }
        finally
        {
            _rebuildingProfiles = false;
        }

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(SelectedProfile));
    }

    private void RefreshHotkeys()
    {
        var items = new List<HomeHotkeyItem>(HotkeyActions.Length);
        foreach (TriggerAction action in HotkeyActions)
        {
            string keys = Settings.Hotkeys.Get(action) ?? "";
            string error = PageGuard.Read(() => Services.Input.GetError(action), null, "the hotkey state") ?? "";

            items.Add(new HomeHotkeyItem(
                TriggerActionText.Name(action),
                string.IsNullOrWhiteSpace(keys) ? "Not set" : keys,
                error));
        }

        if (items.SequenceEqual(Hotkeys))
        {
            return;
        }

        Hotkeys.Clear();
        foreach (HomeHotkeyItem item in items)
        {
            Hotkeys.Add(item);
        }
    }
}
