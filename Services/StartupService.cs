using System;
using System.IO;
using Microsoft.Win32;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// "Start with Windows": adds ScreenCurtain to (or removes it from) the list of programs Windows
/// starts when the user signs in. This is the per-user list, so no administrator rights are needed.
/// The setting General.StartWithWindows is the wish; this class makes Windows match it.
/// </summary>
public sealed class StartupService : IStartupService, IStartable, IDisposable
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ScreenCurtain";

    private readonly AppServices _services;
    private bool _started;
    private bool _disposed;

    public StartupService(AppServices services)
    {
        _services = services;
    }

    private AppSettings Settings => _services.Settings.Current;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;

        try
        {
            _services.Settings.Changed += OnSettingsChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not watch the start-with-Windows setting.", ex);
        }

        MatchSetting();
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
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the start-with-Windows listener.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, this))
        {
            return;
        }

        if (e.Affects(SettingsSection.General))
        {
            MatchSetting();
        }
    }

    // ------------------------------------------------------------------ IStartupService

    public bool IsEnabled()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(ReadRegisteredCommand());
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the Windows start-up list.", ex);
            return false;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        if (!Write(enabled))
        {
            return false;
        }

        try
        {
            // Keep the saved setting in step, otherwise the next settings change would undo this.
            if (Settings.General.StartWithWindows != enabled)
            {
                Settings.General.StartWithWindows = enabled;
                _services.Settings.NotifyChanged(SettingsSection.General, this);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not store the start-with-Windows setting.", ex);
        }

        return true;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Makes the Windows start-up list match the setting (also repairs the path if the .exe was moved).</summary>
    private void MatchSetting()
    {
        try
        {
            bool wanted = Settings.General.StartWithWindows;
            string? registered = ReadRegisteredCommand();

            if (wanted)
            {
                string? expected = BuildCommand();
                if (expected is not null && !string.Equals(registered, expected, StringComparison.OrdinalIgnoreCase))
                {
                    Write(true);
                }
            }
            else if (registered is not null)
            {
                Write(false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the Windows start-up list.", ex);
        }
    }

    private static string? ReadRegisteredCommand()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) as string;
    }

    /// <summary>The command Windows should run: the full path of this .exe in quotes. Null when unknown.</summary>
    private static string? BuildCommand()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        // When started through "dotnet ScreenCurtain.dll" (developers only) the process is
        // dotnet.exe; registering that would start nothing useful.
        string fileName = Path.GetFileNameWithoutExtension(path);
        if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return "\"" + path + "\"";
    }

    private static bool Write(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                Log.Warn("The Windows start-up list could not be opened.");
                return false;
            }

            if (enabled)
            {
                string? command = BuildCommand();
                if (command is null)
                {
                    Log.Warn("Start with Windows: the location of ScreenCurtain.exe is unknown.");
                    return false;
                }

                key.SetValue(ValueName, command, RegistryValueKind.String);
                Log.Info("Start with Windows: on.");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Info("Start with Windows: off.");
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not change the Windows start-up list.", ex);
            return false;
        }
    }
}
