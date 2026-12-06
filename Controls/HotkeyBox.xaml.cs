using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Services;
// Both WPF (System.Windows) and the app's settings have a type with this name; here it is always the app's.
using TriggerAction = ScreenCurtain.Models.TriggerAction;

namespace ScreenCurtain.Controls;

/// <summary>
/// Shows one hotkey ("Ctrl+Shift+F9") as a button. Clicking it starts recording: the next key
/// combination that is pressed becomes the new hotkey, after checking that it is usable and
/// not taken by another program or another ScreenCurtain action.
/// While recording, all ScreenCurtain hotkeys are switched off so pressing the old combination
/// does not run it; they are ALWAYS switched back on when recording ends, however it ends.
/// </summary>
public partial class HotkeyBox : UserControl
{
    private const string NotSetText = "Not set";
    private const string RecordingText = "Press the new keys...";

    /// <summary>Recording gives up by itself after this long, so the hotkeys are never left switched off.</summary>
    private static readonly TimeSpan RecordingTimeout = TimeSpan.FromSeconds(15);

    private static readonly TriggerAction[] AllActions =
    {
        TriggerAction.ToggleCurtain,
        TriggerAction.NextCoverType,
        TriggerAction.SwitchMode,
        TriggerAction.Panic
    };

    /// <summary>The key combination as text, e.g. "Ctrl+Shift+F9"; "" = no hotkey. Binds two-way by default.</summary>
    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey),
        typeof(string),
        typeof(HotkeyBox),
        new FrameworkPropertyMetadata(
            "",
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnHotkeyChanged));

    /// <summary>The action this hotkey belongs to (used to spot a combination another action already has).</summary>
    public static readonly DependencyProperty HotkeyActionProperty = DependencyProperty.Register(
        nameof(HotkeyAction),
        typeof(TriggerAction),
        typeof(HotkeyBox),
        new PropertyMetadata(TriggerAction.None));

    private bool _recording;
    private DispatcherTimer? _timeout;

    public HotkeyBox()
    {
        InitializeComponent();

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        IsKeyboardFocusWithinChanged += OnKeyboardFocusWithinChanged;
        Unloaded += OnUnloaded;

        UpdateButtonText();
    }

    public string Hotkey
    {
        get => (string)GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    public TriggerAction HotkeyAction
    {
        get => (TriggerAction)GetValue(HotkeyActionProperty);
        set => SetValue(HotkeyActionProperty, value);
    }

    private static void OnHotkeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyBox box)
        {
            box.UpdateButtonText();
        }
    }

    // ------------------------------------------------------------------ start and stop recording

    private void OnKeyButtonClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_recording)
            {
                StopRecording(); // a second click cancels
                ShowMessage("");
            }
            else
            {
                StartRecording();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: click failed.", ex);
            StopRecording();
        }
    }

    private void StartRecording()
    {
        ShowMessage("");

        // Key presses only arrive here while the button has the keyboard focus.
        KeyButton.Focus();
        if (!IsKeyboardFocusWithin)
        {
            ShowMessage("Could not start recording. Click the button again.");
            return;
        }

        _recording = true;

        try
        {
            App.Services.Input.Suspend();
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not pause the hotkeys.", ex);
        }

        if (_timeout is null)
        {
            _timeout = new DispatcherTimer { Interval = RecordingTimeout };
            _timeout.Tick += OnTimeout;
        }

        _timeout.Stop();
        _timeout.Start();

        UpdateButtonText();
    }

    /// <summary>Ends recording (if it is running) and switches the hotkeys back on. Never throws.</summary>
    private void StopRecording()
    {
        if (!_recording)
        {
            return;
        }

        _recording = false;

        try
        {
            _timeout?.Stop();
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not stop the timer.", ex);
        }

        try
        {
            App.Services.Input.Resume();
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not switch the hotkeys back on.", ex);
        }

        try
        {
            UpdateButtonText();
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not update the text.", ex);
        }
    }

    private void OnTimeout(object? sender, EventArgs e)
    {
        if (_recording)
        {
            StopRecording();
            ShowMessage("No keys were pressed, so nothing was changed.");
        }
        else
        {
            _timeout?.Stop();
        }
    }

    private void OnKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Clicking somewhere else, or switching to another window, cancels the recording.
        if (_recording && e.NewValue is bool hasFocus && !hasFocus)
        {
            StopRecording();
            ShowMessage("");
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopRecording();
    }

    // ------------------------------------------------------------------ key presses

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_recording)
        {
            // Keeps a lone Alt press from opening the window menu while recording.
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording)
        {
            return;
        }

        // While recording, no key press may do its normal job (Space would click the button, Tab would move on).
        e.Handled = true;

        try
        {
            HandleRecordedKey(e);
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not read the key press.", ex);
            StopRecording();
            ShowMessage("That did not work. Nothing was changed.");
        }
    }

    private void HandleRecordedKey(KeyEventArgs e)
    {
        // With Alt held down WPF reports Key.System and puts the real key in SystemKey.
        Key key = e.Key;
        if (key == Key.System)
        {
            key = e.SystemKey;
        }
        else if (key == Key.ImeProcessed)
        {
            key = e.ImeProcessedKey;
        }
        else if (key == Key.DeadCharProcessed)
        {
            key = e.DeadCharProcessedKey;
        }

        if (key == Key.None || IsModifierKey(key))
        {
            return; // only Ctrl / Alt / Shift / Win so far: keep waiting for the main key
        }

        ModifierKeys modifiers = Keyboard.Modifiers;

        if (key == Key.Escape)
        {
            StopRecording();
            ShowMessage("");
            return;
        }

        if (modifiers == ModifierKeys.None && (key == Key.Back || key == Key.Delete))
        {
            StopRecording();
            ShowMessage("");
            SetCurrentValue(HotkeyProperty, "");
            return;
        }

        if (modifiers == ModifierKeys.None && !WorksWithoutModifier(key))
        {
            ShowMessage("Hold Ctrl, Alt or Shift together with that key. Only F1 to F24, Pause, Scroll Lock and Insert work on their own.");
            RestartTimeout();
            return; // stay in recording mode so the user can try again right away
        }

        if (modifiers == ModifierKeys.Shift && IsTypingKey(key))
        {
            ShowMessage("Shift with that key is needed for normal typing. Add Ctrl or Alt as well.");
            RestartTimeout();
            return;
        }

        var gesture = new HotkeyGesture(modifiers, key);
        string text = gesture.ToString();

        // The text is what gets saved: make sure it can be read back as the very same combination.
        if (KeyInterop.VirtualKeyFromKey(key) == 0 ||
            !HotkeyGesture.TryParse(text, out HotkeyGesture readBack, out _) ||
            readBack != gesture)
        {
            ShowMessage("That key cannot be used in a hotkey. Try another one.");
            RestartTimeout();
            return;
        }

        string current = Hotkey ?? "";
        if (string.Equals(text, current, StringComparison.OrdinalIgnoreCase))
        {
            StopRecording(); // the same combination as before: nothing to do
            ShowMessage("");
            return;
        }

        string? usedBy = FindOtherActionUsing(gesture);
        if (usedBy is not null)
        {
            StopRecording();
            ShowMessage($"{text} is already used for \"{usedBy}\". The hotkey was not changed.");
            return;
        }

        // Ask while the hotkeys are still switched off, so our own combinations do not get in the way.
        bool available;
        try
        {
            available = App.Services.Input.IsAvailable(gesture);
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not check whether the combination is free.", ex);
            available = true; // if it really is taken, the page shows the reason under the row afterwards
        }

        // Switch the hotkeys back on first; the new value then goes through the normal "setting changed" path.
        StopRecording();

        if (!available)
        {
            ShowMessage($"{text} is already used by another program. The hotkey was not changed.");
            return;
        }

        ShowMessage("");
        SetCurrentValue(HotkeyProperty, text);
    }

    private void RestartTimeout()
    {
        if (_timeout is not null && _recording)
        {
            _timeout.Stop();
            _timeout.Start();
        }
    }

    private static bool IsModifierKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin;

    /// <summary>Keys that are safe as a hotkey on their own, because nothing is typed with them.</summary>
    private static bool WorksWithoutModifier(Key key) =>
        (key >= Key.F1 && key <= Key.F24) || key == Key.Pause || key == Key.Scroll || key == Key.Insert;

    /// <summary>Letters, digits, space and punctuation: with only Shift they are needed for typing.</summary>
    private static bool IsTypingKey(Key key) =>
        (key >= Key.A && key <= Key.Z)
        || (key >= Key.D0 && key <= Key.D9)
        || (key >= Key.NumPad0 && key <= Key.NumPad9)
        || key == Key.Space
        || (key >= Key.Oem1 && key <= Key.Oem102)
        || key == Key.Multiply || key == Key.Add || key == Key.Subtract || key == Key.Decimal || key == Key.Divide;

    /// <summary>Name of another ScreenCurtain action that already has this combination, or null.</summary>
    private string? FindOtherActionUsing(HotkeyGesture gesture)
    {
        try
        {
            HotkeySettings hotkeys = App.Services.Settings.Current.Hotkeys;
            TriggerAction own = HotkeyAction;

            foreach (TriggerAction action in AllActions)
            {
                if (action == own)
                {
                    continue;
                }

                if (HotkeyGesture.TryParse(hotkeys.Get(action), out HotkeyGesture other, out _) && other == gesture)
                {
                    return ActionName(action);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Hotkey box: could not compare with the other hotkeys.", ex);
        }

        return null;
    }

    private static string ActionName(TriggerAction action) => action switch
    {
        TriggerAction.ToggleCurtain => "Toggle curtain",
        TriggerAction.NextCoverType => "Switch cover type",
        TriggerAction.SwitchMode => "Switch mode",
        TriggerAction.Panic => "Panic",
        _ => "another action"
    };

    // ------------------------------------------------------------------ display

    private void UpdateButtonText()
    {
        if (KeyButton is null)
        {
            return; // a value arrived before the control finished loading
        }

        if (_recording)
        {
            KeyButton.Content = RecordingText;
            return;
        }

        string keys = Hotkey ?? "";
        KeyButton.Content = string.IsNullOrWhiteSpace(keys) ? NotSetText : keys;
    }

    private void ShowMessage(string text)
    {
        if (MessageText is null)
        {
            return;
        }

        MessageText.Text = text;
        MessageText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
