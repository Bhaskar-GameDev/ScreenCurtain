using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// Global hotkeys that work while any other app has the focus.
/// Uses the Windows RegisterHotKey API with a hidden message-only window.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _callbacks = new();
    private readonly Dictionary<int, HotkeyGesture> _gestures = new();
    private int _nextId = 1;

    public HotkeyService()
    {
        var parameters = new HwndSourceParameters("ScreenCurtain.Hotkeys")
        {
            ParentWindow = NativeMethods.HWND_MESSAGE, // message-only: never visible
            WindowStyle = 0
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    /// <summary>
    /// Registers one hotkey. Returns false with a readable reason if Windows refuses,
    /// which normally means another program already uses that combination.
    /// </summary>
    public bool TryRegister(HotkeyGesture gesture, Action callback, out string? error)
    {
        error = null;

        uint modifiers = NativeMethods.MOD_NOREPEAT;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= NativeMethods.MOD_ALT;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= NativeMethods.MOD_CONTROL;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= NativeMethods.MOD_SHIFT;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= NativeMethods.MOD_WIN;

        int virtualKey = KeyInterop.VirtualKeyFromKey(gesture.Key);
        if (virtualKey == 0)
        {
            error = $"{gesture} cannot be used as a global hotkey.";
            return false;
        }

        int id = _nextId++;
        if (!NativeMethods.RegisterHotKey(_source.Handle, id, modifiers, (uint)virtualKey))
        {
            int code = Marshal.GetLastWin32Error();
            error = code == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED
                ? $"{gesture} is already used by another program."
                : $"{gesture} could not be registered (Windows error {code}).";
            return false;
        }

        _callbacks[id] = callback;
        _gestures[id] = gesture;
        return true;
    }

    /// <summary>
    /// Tells whether a combination is free. False means another program already owns it.
    /// A combination ScreenCurtain itself has registered counts as free.
    /// </summary>
    public bool IsAvailable(HotkeyGesture gesture)
    {
        if (_gestures.ContainsValue(gesture))
        {
            return true;
        }

        // Try it for real, then give it straight back.
        if (!TryRegister(gesture, () => { }, out _))
        {
            return false;
        }

        int id = _nextId - 1;
        NativeMethods.UnregisterHotKey(_source.Handle, id);
        _callbacks.Remove(id);
        _gestures.Remove(id);
        return true;
    }

    public void UnregisterAll()
    {
        foreach (int id in _callbacks.Keys)
        {
            NativeMethods.UnregisterHotKey(_source.Handle, id);
        }
        _callbacks.Clear();
        _gestures.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && _callbacks.TryGetValue(wParam.ToInt32(), out Action? callback))
        {
            handled = true;
            try
            {
                callback();
            }
            catch (Exception ex)
            {
                Log.Error("A hotkey action failed.", ex);
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
