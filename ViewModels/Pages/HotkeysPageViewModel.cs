using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The Hotkeys page: the key combination of each action, the mouse side buttons,
/// and the "hold to lift" safety option. Every change is applied and saved at once.
/// </summary>
public sealed class HotkeysPageViewModel : PageViewModel
{
    private bool _subscribed;

    public HotkeysPageViewModel(AppServices services)
        : base(services, "Hotkeys", "")
    {
        // The rows only remember HOW to read and write their hotkey; nothing is read from the services yet.
        Rows = new ObservableCollection<HotkeyRow>
        {
            CreateRow(TriggerAction.ToggleCurtain),
            CreateRow(TriggerAction.NextCoverType),
            CreateRow(TriggerAction.SwitchMode),
            CreateRow(TriggerAction.Panic)
        };

        ActionChoices = new List<ActionChoice>
        {
            new(TriggerAction.None, "Nothing (button works as usual)"),
            new(TriggerAction.ToggleCurtain, "Drop or lift the curtain"),
            new(TriggerAction.NextCoverType, "Switch cover type"),
            new(TriggerAction.SwitchMode, "Switch mode"),
            new(TriggerAction.Panic, "Panic (curtain and microphone mute)")
        };

        Subscribe();
    }

    // ------------------------------------------------------------------ hotkeys

    public ObservableCollection<HotkeyRow> Rows { get; }

    private HotkeyRow CreateRow(TriggerAction action)
    {
        return new HotkeyRow(
            action,
            TriggerActionText.Name(action),
            TriggerActionText.Description(action),
            readKeys: () => Settings.Hotkeys.Get(action) ?? "",
            writeKeys: keys => WriteKeys(action, keys),
            readError: () => PageGuard.Read(() => Services.Input.GetError(action), null, "the hotkey state") ?? "");
    }

    private void WriteKeys(TriggerAction action, string keys)
    {
        Settings.Hotkeys.Set(action, keys);

        // The input service hears this, registers the hotkeys again and reports back (BindingsChanged).
        Services.Settings.NotifyChanged(SettingsSection.Hotkeys, this);
        RefreshRows();
    }

    private void RefreshRows()
    {
        foreach (HotkeyRow row in Rows)
        {
            row.Refresh();
        }
    }

    // ------------------------------------------------------------------ mouse side buttons

    /// <summary>The actions a mouse side button can be given.</summary>
    public IReadOnlyList<ActionChoice> ActionChoices { get; }

    public bool MouseEnabled
    {
        get => Settings.Mouse.Enabled;
        set
        {
            if (Settings.Mouse.Enabled == value)
            {
                return;
            }

            Settings.Mouse.Enabled = value;
            Commit(SettingsSection.Mouse);
        }
    }

    /// <summary>Side button 4, usually "Back".</summary>
    public TriggerAction Button4Action
    {
        get => Settings.Mouse.Button4Action;
        set
        {
            if (Settings.Mouse.Button4Action == value)
            {
                return;
            }

            Settings.Mouse.Button4Action = value;
            Commit(SettingsSection.Mouse);
        }
    }

    /// <summary>Side button 5, usually "Forward".</summary>
    public TriggerAction Button5Action
    {
        get => Settings.Mouse.Button5Action;
        set
        {
            if (Settings.Mouse.Button5Action == value)
            {
                return;
            }

            Settings.Mouse.Button5Action = value;
            Commit(SettingsSection.Mouse);
        }
    }

    public bool BlockNormalAction
    {
        get => Settings.Mouse.BlockNormalAction;
        set
        {
            if (Settings.Mouse.BlockNormalAction == value)
            {
                return;
            }

            Settings.Mouse.BlockNormalAction = value;
            Commit(SettingsSection.Mouse);
        }
    }

    // ------------------------------------------------------------------ safety

    /// <summary>"Hold to lift": lifting the curtain needs the key held down for a moment.</summary>
    public bool SafeReveal
    {
        get => Settings.Safety.SafeReveal;
        set
        {
            if (Settings.Safety.SafeReveal == value)
            {
                return;
            }

            Settings.Safety.SafeReveal = value;
            Commit(SettingsSection.Safety);
        }
    }

    /// <summary>How long the key must be held, 0.3 to 3 seconds.</summary>
    public double HoldSeconds
    {
        get => Settings.Safety.HoldSeconds;
        set
        {
            if (double.IsNaN(value))
            {
                return;
            }

            double seconds = Math.Round(Math.Clamp(value, 0.3, 3.0), 1);
            if (Math.Abs(seconds - Settings.Safety.HoldSeconds) < 0.0001)
            {
                return;
            }

            Settings.Safety.HoldSeconds = seconds;
            Commit(SettingsSection.Safety);
            OnPropertyChanged(nameof(HoldSecondsText));
        }
    }

    public string HoldSecondsText =>
        Settings.Safety.HoldSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " seconds";

    /// <summary>What the Panic key does with the current settings.</summary>
    public string PanicText => Settings.Audio.PanicMutesMic
        ? "The Panic key drops the curtain and mutes your microphone in one press. Give it a combination you can hit without looking."
        : "The Panic key drops the curtain in one press. Muting the microphone with it is switched off on the Audio and Notifications page.";

    // ------------------------------------------------------------------ refreshing

    protected override void OnActivated()
    {
        Subscribe();
        RefreshAll();
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        RefreshAll();
    }

    /// <summary>Starts listening for "hotkeys were registered again". Safe to call more than once.</summary>
    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        try
        {
            Services.Input.BindingsChanged -= OnBindingsChanged;
            Services.Input.BindingsChanged += OnBindingsChanged;
            _subscribed = true;
        }
        catch (Exception ex)
        {
            Log.Warn("Hotkeys page: could not listen to the input service yet (" + ex.Message + ").");
        }
    }

    private void OnBindingsChanged(object? sender, EventArgs e)
    {
        PageGuard.Run(RefreshRows, "refresh the hotkey list");
    }

    private void RefreshAll()
    {
        try
        {
            RefreshRows();
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("Could not refresh the Hotkeys page.", ex);
        }
    }
}
