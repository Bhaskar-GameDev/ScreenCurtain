using System;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>One line of the hotkey summary on the Home page: what the action is, its keys, and any problem.</summary>
public sealed record HomeHotkeyItem(string Name, string Keys, string Error);

/// <summary>Plain-English names of the things a hotkey or mouse button can do (shared by the Home and Hotkeys pages).</summary>
internal static class TriggerActionText
{
    public static string Name(TriggerAction action) => action switch
    {
        TriggerAction.ToggleCurtain => "Toggle curtain",
        TriggerAction.NextCoverType => "Switch cover type",
        TriggerAction.SwitchMode => "Switch mode",
        TriggerAction.Panic => "Panic",
        _ => "Nothing"
    };

    public static string Description(TriggerAction action) => action switch
    {
        TriggerAction.ToggleCurtain => "Drops the curtain, or lifts it when it is already on.",
        TriggerAction.NextCoverType => "Steps through the covers: solid color, image, blur, freeze.",
        TriggerAction.SwitchMode => "Switches between Mode 1 (Full Curtain) and Mode 2 (Viewer-Only Curtain).",
        TriggerAction.Panic => "Drops the curtain and mutes your microphone in one press.",
        _ => ""
    };
}

/// <summary>
/// Small safety net for the dashboard pages: reading from a service must never crash the
/// dashboard, so a failed read is written to the log and a harmless value is shown instead.
/// </summary>
internal static class PageGuard
{
    public static T Read<T>(Func<T> read, T fallback, string what)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            Log.Error("Dashboard: could not read " + what + ".", ex);
            return fallback;
        }
    }

    public static void Run(Action action, string what)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Error("Dashboard: could not " + what + ".", ex);
        }
    }
}
