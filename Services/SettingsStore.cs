using System;
using System.Windows.Threading;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// The live settings object plus "something changed" notifications and automatic saving.
/// See <see cref="ISettingsStore"/> for how the rest of the app uses it.
/// </summary>
public sealed class SettingsStore : ISettingsStore
{
    private readonly SettingsService _file = new();
    private readonly DispatcherTimer _saveTimer;

    public SettingsStore()
    {
        Current = _file.Load(out string? warning);
        LoadWarning = warning;

        // Sliders and text boxes change settings many times per second: save once things settle.
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    public AppSettings Current { get; private set; }

    public string FolderPath => _file.FolderPath;

    /// <summary>Set when the settings file was unreadable at start-up and defaults were used.</summary>
    public string? LoadWarning { get; }

    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public void NotifyChanged(SettingsSection section, object? source = null)
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        Raise(section, source);
    }

    public void Replace(AppSettings settings, object? source = null)
    {
        settings.Normalize();
        Current = settings;
        SaveNow();
        Raise(SettingsSection.All, source);
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        _file.Save(Current);
    }

    private void Raise(SettingsSection section, object? source)
    {
        EventHandler<SettingsChangedEventArgs>? handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        var args = new SettingsChangedEventArgs(section, source);

        // One misbehaving listener must not stop the others from hearing about the change.
        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<SettingsChangedEventArgs>)handler)(this, args);
            }
            catch (Exception ex)
            {
                Log.Error($"A settings listener failed ({section}).", ex);
            }
        }
    }
}
