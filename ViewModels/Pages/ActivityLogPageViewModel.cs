using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The "Activity Log" page: when the curtain went on or off and what triggered it.
/// The list on screen is bound directly to the log's own collection, so new entries
/// appear by themselves.
/// </summary>
public sealed class ActivityLogPageViewModel : PageViewModel
{
    /// <summary>Stand-in used only if the log cannot be reached (keeps the page working).</summary>
    private readonly ObservableCollection<ActivityEntry> _noEntries = new();

    /// <summary>The collection whose changes we are listening to (to unsubscribe from the same one later).</summary>
    private ObservableCollection<ActivityEntry>? _watched;

    public ActivityLogPageViewModel(AppServices services)
        : base(services, "Activity Log", "")
    {
        ClearCommand = new RelayCommand(Clear);
    }

    /// <summary>All entries, newest first (the log's own list).</summary>
    public ObservableCollection<ActivityEntry> Entries
    {
        get
        {
            try
            {
                return Services.Activity?.Entries ?? _noEntries;
            }
            catch (Exception)
            {
                return _noEntries;
            }
        }
    }

    /// <summary>The on/off switch "Keep an activity log".</summary>
    public bool ActivityLogEnabled
    {
        get => Settings.General.ActivityLogEnabled;
        set
        {
            if (Settings.General.ActivityLogEnabled == value)
            {
                return;
            }

            Settings.General.ActivityLogEnabled = value;
            Commit(SettingsSection.General);
            OnPropertyChanged(nameof(EmptyText));
        }
    }

    public bool HasEntries => Entries.Count > 0;

    public bool HasNoEntries => Entries.Count == 0;

    /// <summary>What to show instead of the list while it is empty.</summary>
    public string EmptyText => Settings.General.ActivityLogEnabled
        ? "Nothing has been recorded yet. Entries appear here when the curtain goes on or off."
        : "The log is empty and switched off. Turn it on above to record when the curtain goes on or off.";

    public string CountText
    {
        get
        {
            int count = Entries.Count;
            return count == 1 ? "1 entry, newest first" : $"{count} entries, newest first";
        }
    }

    public ICommand ClearCommand { get; }

    // ------------------------------------------------------------------ page life cycle

    protected override void OnActivated()
    {
        // Watch the list only while the page is on screen, to keep the "empty" line and the count right.
        try
        {
            StopWatching();
            _watched = Entries;
            _watched.CollectionChanged += OnEntriesChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Activity Log page: could not watch the log.", ex);
        }

        OnPropertyChanged(string.Empty);
    }

    protected override void OnDeactivated()
    {
        StopWatching();
    }

    private void StopWatching()
    {
        try
        {
            if (_watched is not null)
            {
                _watched.CollectionChanged -= OnEntriesChanged;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Activity Log page: could not stop watching the log.", ex);
        }

        _watched = null;
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RaiseCountChanged();

    private void RaiseCountChanged()
    {
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(HasNoEntries));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>The "Clear log" button.</summary>
    private void Clear()
    {
        try
        {
            Services.Activity.Clear();
        }
        catch (Exception ex)
        {
            Log.Error("Activity Log page: could not clear the log.", ex);
        }

        RaiseCountChanged();
    }
}
