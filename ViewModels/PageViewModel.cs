using System.Runtime.CompilerServices;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels;

/// <summary>
/// Base class of every dashboard page's view model.
///
/// A setting property on a page looks like this ("change it, then Commit"):
///
///     public double BlurStrength
///     {
///         get => Settings.Cover.BlurStrength;
///         set { Settings.Cover.BlurStrength = value; Commit(SettingsSection.Cover); }
///     }
///
/// Commit applies the change everywhere at once and saves it: no Save button needed.
/// </summary>
public abstract class PageViewModel : ObservableObject
{
    protected PageViewModel(AppServices services, string title, string glyph)
    {
        Services = services;
        Title = title;
        Glyph = glyph;

        // Constructors run before the services are started, but the settings store itself already exists.
        Services.Settings.Changed += OnStoreChanged;
    }

    protected AppServices Services { get; }

    /// <summary>Always the current settings object (never cache it in a field).</summary>
    protected AppSettings Settings => Services.Settings.Current;

    /// <summary>Name shown in the sidebar and as the page heading.</summary>
    public string Title { get; }

    /// <summary>Icon character from the "Segoe MDL2 Assets" font, e.g. "".</summary>
    public string Glyph { get; }

    /// <summary>True while this page is the one shown in the dashboard.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Called by the dashboard when the page is shown (start previews and timers here).</summary>
    public void Activate()
    {
        if (IsActive) return;
        IsActive = true;
        OnActivated();
    }

    /// <summary>Called by the dashboard when the page is hidden or the dashboard closes (stop timers here).</summary>
    public void Deactivate()
    {
        if (!IsActive) return;
        IsActive = false;
        OnDeactivated();
    }

    protected virtual void OnActivated() { }

    protected virtual void OnDeactivated() { }

    /// <summary>
    /// Call after changing something in Settings: notifies the rest of the app, schedules the
    /// save, and refreshes the bound property (the calling property by default).
    /// </summary>
    protected void Commit(SettingsSection section, [CallerMemberName] string? propertyName = null)
    {
        Services.Settings.NotifyChanged(section, this);
        OnPropertyChanged(propertyName);
    }

    private void OnStoreChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, this))
        {
            return; // our own change: the property already raised its notification
        }

        OnSettingsChangedElsewhere(e.Section);
    }

    /// <summary>
    /// Settings were changed by something other than this page (hotkey, tray, profile, reset).
    /// The default refreshes every binding of the page; override to also rebuild lists.
    /// </summary>
    protected virtual void OnSettingsChangedElsewhere(SettingsSection section)
    {
        OnPropertyChanged(string.Empty);
    }
}
