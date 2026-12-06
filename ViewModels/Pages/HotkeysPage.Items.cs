using System;
using ScreenCurtain.Models;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// One row of the Hotkeys page: an action (for example "Toggle curtain"), the key combination
/// that runs it, and the reason when Windows refused to register that combination.
/// </summary>
public sealed class HotkeyRow : ObservableObject
{
    private readonly Func<string> _readKeys;
    private readonly Action<string> _writeKeys;
    private readonly Func<string> _readError;

    public HotkeyRow(
        TriggerAction trigger,
        string name,
        string description,
        Func<string> readKeys,
        Action<string> writeKeys,
        Func<string> readError)
    {
        Trigger = trigger;
        Name = name;
        Description = description;
        _readKeys = readKeys;
        _writeKeys = writeKeys;
        _readError = readError;
        ClearCommand = new RelayCommand(() => Keys = "");
    }

    /// <summary>Which action this row is about.</summary>
    public TriggerAction Trigger { get; }

    public string Name { get; }

    public string Description { get; }

    /// <summary>The combination as text, e.g. "Ctrl+Shift+F9"; "" = no hotkey.</summary>
    public string Keys
    {
        get => _readKeys();
        set
        {
            string keys = value ?? "";
            if (string.Equals(keys, _readKeys(), StringComparison.Ordinal))
            {
                return;
            }

            _writeKeys(keys);
            Refresh();
        }
    }

    /// <summary>Why the hotkey does not work right now, or "" when it is fine.</summary>
    public string Error => _readError();

    public RelayCommand ClearCommand { get; }

    /// <summary>Re-reads keys and error (after the hotkeys were registered again or the settings changed).</summary>
    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>One entry of the "what does this mouse button do" lists.</summary>
public sealed record ActionChoice(TriggerAction Value, string Name);
