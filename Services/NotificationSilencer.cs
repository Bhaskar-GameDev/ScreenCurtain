using System;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// "Notification silencing". Windows has NO supported way for an app to switch Do Not Disturb
/// (Focus Assist) on. The best fallback: while ScreenCurtain is armed, switch off the per-user
/// Windows setting "show notification banners" and put the old value back afterwards.
/// The old value is also written to a small file first, so that it is restored at the next
/// start even if the app (or the PC) crashed while notifications were silenced.
/// </summary>
public sealed class NotificationSilencer : INotificationSilencer, IStartable, IDisposable
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string ValueName = "ToastEnabled";
    private const string MarkerFileName = "notifications-restore.txt";
    private const string AbsentMarker = "absent"; // the registry value did not exist (Windows then shows banners)

    private readonly AppServices _services;
    private bool _started;
    private bool _disposed;
    private bool _failureLogged;

    public NotificationSilencer(AppServices services)
    {
        _services = services;
    }

    private AppSettings Settings => _services.Settings.Current;

    private string MarkerPath => Path.Combine(_services.Settings.FolderPath, MarkerFileName);

    public bool IsActive { get; private set; }

    public string Description =>
        "While ScreenCurtain is armed, it switches off the Windows setting that shows notification " +
        "banners for your account, and switches it back when you disarm or exit. " +
        "Windows does not let apps turn on Do Not Disturb themselves, and some Windows versions " +
        "only notice this change after a moment or after you sign out and back in. " +
        "To be completely sure, turn on Do Not Disturb yourself: press Win+N on Windows 11, or open " +
        "the Action Center (Win+A) on Windows 10 and choose Focus assist.";

    public event EventHandler? IsActiveChanged;

    // ------------------------------------------------------------------ life cycle

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;

        // A leftover marker means the last run ended without cleaning up: put the user's own
        // notification setting back before doing anything else.
        try
        {
            if (File.Exists(MarkerPath))
            {
                Log.Warn("Notifications were still silenced from the last run; restoring the Windows setting.");
                Restore();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not check for a leftover notification marker.", ex);
        }

        try
        {
            _services.Settings.Changed += OnSettingsChanged;
            _services.Engine.StateChanged += OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up notification silencing.", ex);
        }

        Update();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            _services.Settings.Changed -= OnSettingsChanged;
            _services.Engine.StateChanged -= OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the notification listeners.", ex);
        }

        if (IsActive)
        {
            Deactivate();
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.Notifications) || e.Affects(SettingsSection.Armed))
        {
            Update();
        }
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => Update();

    // ------------------------------------------------------------------ on / off

    private void Update()
    {
        if (!_started)
        {
            return;
        }

        try
        {
            bool wanted = !_disposed && _services.Engine.IsArmed && Settings.Notifications.SilenceWhileArmed;
            if (wanted == IsActive)
            {
                return;
            }

            if (wanted)
            {
                Activate();
            }
            else
            {
                Deactivate();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update notification silencing.", ex);
        }
    }

    private void Activate()
    {
        try
        {
            // 1. Remember the user's own value on disk BEFORE changing anything. Never overwrite
            //    an existing marker: it holds the real original value from an earlier attempt.
            if (!File.Exists(MarkerPath))
            {
                int? previous = ReadToastEnabled();
                Directory.CreateDirectory(_services.Settings.FolderPath);
                File.WriteAllText(
                    MarkerPath,
                    previous.HasValue ? previous.Value.ToString(CultureInfo.InvariantCulture) : AbsentMarker);
            }

            // 2. Switch the banners off.
            using (RegistryKey? key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true))
            {
                if (key is null)
                {
                    throw new InvalidOperationException("The notification settings key could not be opened.");
                }
                key.SetValue(ValueName, 0, RegistryValueKind.DWord);
            }

            BroadcastSettingChange();
            SetActive(true);
            Log.Info("Notification banners switched off while armed.");
        }
        catch (Exception ex)
        {
            if (!_failureLogged)
            {
                _failureLogged = true;
                Log.Error("Could not silence notifications.", ex);
            }

            // Leave nothing half done: put back whatever the marker says and remove it.
            Restore();
            SetActive(false);
        }
    }

    private void Deactivate()
    {
        Restore();
        SetActive(false);
        Log.Info("Notification banners restored.");
    }

    /// <summary>Puts back the value saved in the marker file, then deletes the marker. Never throws.</summary>
    private void Restore()
    {
        try
        {
            string path = MarkerPath;
            if (!File.Exists(path))
            {
                return; // nothing was changed by us
            }

            string saved = File.ReadAllText(path).Trim();

            using (RegistryKey? key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true))
            {
                if (key is null)
                {
                    throw new InvalidOperationException("The notification settings key could not be opened.");
                }

                if (int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                {
                    key.SetValue(ValueName, value, RegistryValueKind.DWord);
                }
                else
                {
                    // "absent" (or an unreadable marker): no value at all is the Windows default, banners on.
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
            }

            // Only now, after the registry is back to normal, forget the saved value.
            File.Delete(path);
            BroadcastSettingChange();
        }
        catch (Exception ex)
        {
            // The marker stays, so the next start tries again.
            Log.Error("Could not restore the Windows notification setting.", ex);
        }
    }

    /// <summary>The current value of the Windows switch, or null when it has never been set.</summary>
    private static int? ReadToastEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
        object? value = key?.GetValue(ValueName);
        return value is int number ? number : null;
    }

    /// <summary>Tells running programs that a Windows setting changed, so they may re-read it. Harmless if ignored.</summary>
    private static void BroadcastSettingChange()
    {
        try
        {
            ShellNative.SendNotifyMessage(ShellNative.HWND_BROADCAST, ShellNative.WM_SETTINGCHANGE, UIntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Error("Could not announce the changed notification setting.", ex);
        }
    }

    private void SetActive(bool active)
    {
        if (IsActive == active)
        {
            return;
        }
        IsActive = active;

        EventHandler? handlers = IsActiveChanged;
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
                Log.Error("A notification silencing listener failed.", ex);
            }
        }
    }
}
