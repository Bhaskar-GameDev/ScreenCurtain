using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace ScreenCurtain.Models;

/// <summary>
/// A key combination such as Ctrl+Shift+F9, convertible to and from text
/// so it can be stored in the settings file.
/// </summary>
public readonly record struct HotkeyGesture(ModifierKeys Modifiers, Key Key)
{
    private static readonly Dictionary<string, Key> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Esc"] = Key.Escape,
        ["Del"] = Key.Delete,
        ["Ins"] = Key.Insert,
        ["PgUp"] = Key.PageUp,
        ["PgDn"] = Key.PageDown,
        ["Break"] = Key.Pause,
        ["Plus"] = Key.OemPlus,
        ["Minus"] = Key.OemMinus,
        ["Comma"] = Key.OemComma,
        ["Period"] = Key.OemPeriod,
    };

    /// <summary>Reads text like "Ctrl+Shift+F9". Returns false with a readable reason when it cannot.</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture, out string? error)
    {
        gesture = default;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "No key is set.";
            return false;
        }

        var modifiers = ModifierKeys.None;
        Key key = Key.None;

        string[] parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModifierKeys.Control;
                    continue;
                case "alt":
                    modifiers |= ModifierKeys.Alt;
                    continue;
                case "shift":
                    modifiers |= ModifierKeys.Shift;
                    continue;
                case "win":
                case "windows":
                    modifiers |= ModifierKeys.Windows;
                    continue;
            }

            if (key != Key.None)
            {
                error = $"\"{text}\" contains more than one main key.";
                return false;
            }

            if (!TryParseKey(part, out key))
            {
                error = $"\"{part}\" is not a key name that can be used.";
                return false;
            }
        }

        if (key == Key.None)
        {
            error = $"\"{text}\" has no main key (for example F9).";
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    private static bool TryParseKey(string name, out Key key)
    {
        key = Key.None;

        // "0".."9" mean the number row keys.
        if (name.Length == 1 && char.IsAsciiDigit(name[0]))
        {
            key = Key.D0 + (name[0] - '0');
            return true;
        }

        if (KeyAliases.TryGetValue(name, out key))
        {
            return true;
        }

        // Reject plain numbers: Enum.TryParse would accept them as raw enum values.
        if (name.All(char.IsAsciiDigit))
        {
            return false;
        }

        return Enum.TryParse(name, ignoreCase: true, out key)
               && Enum.IsDefined(typeof(Key), key)
               && key != Key.None;
    }

    /// <summary>Text form, e.g. "Ctrl+Shift+F9".</summary>
    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

        string keyName = Key >= Key.D0 && Key <= Key.D9
            ? ((int)(Key - Key.D0)).ToString()
            : Key.ToString();
        parts.Add(keyName);

        return string.Join("+", parts);
    }
}
