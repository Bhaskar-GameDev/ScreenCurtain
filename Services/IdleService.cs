using System;
using System.Windows;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// "Idle curtain": drops the curtain when the keyboard and mouse have not been touched for
/// the chosen number of minutes. Only checks (every 5 seconds) while the tool is armed and
/// the feature is switched on.
/// </summary>
public sealed class IdleService : IStartable, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly AppServices _services;
    private DispatcherTimer? _timer;
    private bool _started;
    private bool _disposed;

    // True once the curtain was dropped (or was already on) for the current idle period,
    // so one long absence triggers only once. Reset as soon as the user is active again.
    private bool _handledThisIdlePeriod;

    public IdleService(AppServices services)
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
            Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = PollInterval
            };
            _timer.Tick += OnTick;

            _services.Settings.Changed += OnSettingsChanged;
            _services.Engine.StateChanged += OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up the idle curtain.", ex);
        }

        UpdateTimer();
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

            if (_timer is not null)
            {
                _timer.Stop();
                _timer.Tick -= OnTick;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not stop the idle curtain.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.Idle) || e.Affects(SettingsSection.Armed))
        {
            UpdateTimer();
        }
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => UpdateTimer();

    /// <summary>Runs the timer only while the feature can actually do something.</summary>
    private void UpdateTimer()
    {
        try
        {
            if (_timer is null)
            {
                return;
            }

            bool wanted = !_disposed && _services.Engine.IsArmed && Settings.Idle.Enabled;
            if (wanted == _timer.IsEnabled)
            {
                return;
            }

            if (wanted)
            {
                _handledThisIdlePeriod = false;
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                _handledThisIdlePeriod = false;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the idle curtain timer.", ex);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            if (!_services.Engine.IsArmed || !Settings.Idle.Enabled)
            {
                UpdateTimer();
                return;
            }

            long idleMilliseconds = InputNative.GetIdleMilliseconds();
            if (idleMilliseconds < 0)
            {
                return; // Windows could not tell; try again at the next tick
            }

            double limitMilliseconds = Settings.Idle.Minutes * 60_000.0;
            if (double.IsNaN(limitMilliseconds) || limitMilliseconds <= 0)
            {
                return;
            }

            if (idleMilliseconds < limitMilliseconds)
            {
                _handledThisIdlePeriod = false; // the user is (or was just) active
                return;
            }

            if (_handledThisIdlePeriod)
            {
                return;
            }
            _handledThisIdlePeriod = true;

            if (!_services.Engine.IsCurtainOn)
            {
                _services.Engine.SetCurtain(true, "Idle");
            }
        }
        catch (Exception ex)
        {
            Log.Error("The idle check failed.", ex);
        }
    }
}
