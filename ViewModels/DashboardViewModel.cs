using System;
using System.Collections.Generic;
using System.Windows.Input;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels;

/// <summary>
/// The view model of the dashboard window itself: the list of pages in the sidebar, the page
/// that is open, and the bar at the top (status, curtain button, Armed switch).
/// </summary>
public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    private const string Trigger = "Dashboard";

    private readonly AppServices _services;
    private PageViewModel? _selectedPage;
    private bool _hostVisible;
    private bool _disposed;

    public DashboardViewModel(AppServices services, IReadOnlyList<PageViewModel> pages)
    {
        _services = services;
        Pages = pages ?? Array.Empty<PageViewModel>();
        _selectedPage = Pages.Count > 0 ? Pages[0] : null;

        ToggleCurtainCommand = new RelayCommand(ToggleCurtain);

        _services.Engine.StateChanged += OnEngineStateChanged;
        _services.Settings.Changed += OnSettingsChanged;
    }

    private AppSettings Settings => _services.Settings.Current;

    // ------------------------------------------------------------------ pages

    /// <summary>The pages in sidebar order.</summary>
    public IReadOnlyList<PageViewModel> Pages { get; }

    /// <summary>The page that is open. Only the open page of a visible dashboard is "active".</summary>
    public PageViewModel? SelectedPage
    {
        get => _selectedPage;
        set
        {
            // The sidebar always keeps one page chosen: ignore an attempt to choose "nothing".
            if (value is null || ReferenceEquals(value, _selectedPage))
            {
                return;
            }

            PageViewModel? old = _selectedPage;
            _selectedPage = value;

            if (_hostVisible)
            {
                SafePageCall(old, activate: false);
                SafePageCall(value, activate: true);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Called by the dashboard window when it appears or disappears (hidden to the tray or
    /// minimized), so the open page can start and stop its previews and timers.
    /// </summary>
    public void SetHostVisible(bool visible)
    {
        if (_hostVisible == visible)
        {
            return;
        }

        _hostVisible = visible;
        SafePageCall(_selectedPage, activate: visible);

        if (visible)
        {
            RefreshStatus(); // things may have changed while nobody was looking
        }
    }

    private static void SafePageCall(PageViewModel? page, bool activate)
    {
        if (page is null)
        {
            return;
        }

        try
        {
            if (activate)
            {
                page.Activate();
            }
            else
            {
                page.Deactivate();
            }
        }
        catch (Exception ex)
        {
            Log.Error($"The page \"{page.Title}\" failed while being {(activate ? "opened" : "closed")}.", ex);
        }
    }

    // ------------------------------------------------------------------ top bar

    /// <summary>The master switch: off = no automation (hotkeys and the buttons keep working).</summary>
    public bool IsArmed
    {
        get => _services.Engine.IsArmed;
        set
        {
            try
            {
                _services.Engine.SetArmed(value, Trigger);
            }
            catch (Exception ex)
            {
                Log.Error("Could not change the Armed switch.", ex);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(ArmedText));
        }
    }

    public string ArmedText => IsArmed ? "Armed" : "Disarmed";

    public bool IsCurtainOn => _services.Engine.IsCurtainOn;

    public string StatusText => IsCurtainOn ? "CURTAIN ON" : "Screen visible";

    public string ModeText => _services.Engine.Mode == CurtainMode.ViewerOnly
        ? "Mode 2: Viewer-Only Curtain"
        : "Mode 1: Full Curtain";

    public string ToggleButtonText => IsCurtainOn ? "Lift curtain" : "Drop curtain";

    /// <summary>Tool tip of the curtain button: what it does and the hotkey that does the same.</summary>
    public string ToggleToolTip
    {
        get
        {
            string text = IsCurtainOn ? "Show the screen again." : "Hide the screen from viewers now.";
            string hotkey = Settings.Hotkeys.ToggleCurtain;
            return string.IsNullOrWhiteSpace(hotkey) ? text : $"{text} Hotkey: {hotkey}";
        }
    }

    public ICommand ToggleCurtainCommand { get; }

    private void ToggleCurtain()
    {
        try
        {
            _services.Engine.ToggleCurtain(Trigger);
        }
        catch (Exception ex)
        {
            Log.Error("Could not toggle the curtain from the dashboard.", ex);
        }
    }

    // ------------------------------------------------------------------ keeping the bar up to date

    private void OnEngineStateChanged(object? sender, EventArgs e) => RefreshStatus();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Section is SettingsSection.All or SettingsSection.Armed or SettingsSection.Mode or SettingsSection.Hotkeys)
        {
            RefreshStatus();
        }
    }

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(IsArmed));
        OnPropertyChanged(nameof(ArmedText));
        OnPropertyChanged(nameof(IsCurtainOn));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(ToggleButtonText));
        OnPropertyChanged(nameof(ToggleToolTip));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Engine.StateChanged -= OnEngineStateChanged;
        _services.Settings.Changed -= OnSettingsChanged;
        SetHostVisible(false);
    }
}
