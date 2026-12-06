using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The "Masks" page: rectangles that stay covered while ScreenCurtain is armed, drawn on a
/// screenshot of the chosen monitor, plus the one-click switches for desktop icons and taskbar.
/// </summary>
public sealed class MasksPageViewModel : PageViewModel
{
    private MonitorInfo? _selectedMonitor;
    private MaskItemViewModel? _selectedMask;
    private BitmapSource? _snapshot;
    private string _snapshotMonitor = "";
    private DateTime _snapshotTakenUtc = DateTime.MinValue;
    private string _snapshotMessage = "";
    private int _revision;
    private int _otherMonitorMaskCount;
    private bool _desktopIconsHidden;
    private bool _taskbarAutoHide;
    private string _desktopWarning = "";
    private bool _listening;
    private bool _refreshingMonitors;

    public MasksPageViewModel(AppServices services)
        : base(services, "Masks", "")
    {
        Monitors = new ObservableCollection<MonitorInfo>();
        Masks = new ObservableCollection<MaskItemViewModel>();

        CreateMaskCommand = new RelayCommand<Rect>(CreateMask);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected, () => _selectedMask is not null);
    }

    // ------------------------------------------------------------------ master switch

    public bool MasksEnabled
    {
        get => Settings.Masks.Enabled;
        set
        {
            if (Settings.Masks.Enabled == value)
            {
                return; // unchanged: do not rebuild every mask window for nothing
            }

            Settings.Masks.Enabled = value;
            Commit(SettingsSection.Masks);
        }
    }

    /// <summary>True while the master "Armed" switch is off: masks are then not shown anywhere.</summary>
    public bool IsDisarmed
    {
        get
        {
            try
            {
                return !Services.Engine.IsArmed;
            }
            catch (Exception)
            {
                return !Settings.Armed;
            }
        }
    }

    // ------------------------------------------------------------------ monitor and screenshot

    public ObservableCollection<MonitorInfo> Monitors { get; }

    /// <summary>The monitor whose masks are being edited.</summary>
    public MonitorInfo? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            // While the list is refilled the selection box reports "nothing selected": ignore that.
            if (_refreshingMonitors || value is null || Equals(value, _selectedMonitor))
            {
                return;
            }

            _selectedMonitor = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MonitorAspectRatio));
            RebuildMasks();
            TakeScreenshot();
        }
    }

    /// <summary>Width divided by height of the selected monitor (the editor keeps this shape).</summary>
    public double MonitorAspectRatio
    {
        get
        {
            MonitorInfo? monitor = _selectedMonitor;
            return monitor is not null && monitor.Width > 0 && monitor.Height > 0
                ? (double)monitor.Width / monitor.Height
                : 16.0 / 9.0;
        }
    }

    /// <summary>Screenshot of the selected monitor, or null when there is none (yet).</summary>
    public BitmapSource? Snapshot
    {
        get => _snapshot;
        private set
        {
            if (ReferenceEquals(_snapshot, value))
            {
                return;
            }

            _snapshot = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ScreenshotButtonText));
        }
    }

    public string ScreenshotButtonText => _snapshot is null ? "Take screenshot" : "Retake screenshot";

    /// <summary>Explains a failed screenshot. Empty = hidden.</summary>
    public string SnapshotMessage
    {
        get => _snapshotMessage;
        private set => SetProperty(ref _snapshotMessage, value);
    }

    /// <summary>
    /// Takes a new screenshot of the selected monitor. The view calls this from the
    /// "Retake screenshot" button after hiding the dashboard for a moment.
    /// </summary>
    public void TakeScreenshot()
    {
        MonitorInfo? monitor = _selectedMonitor;
        if (monitor is null)
        {
            Snapshot = null;
            SnapshotMessage = "No monitor was found.";
            return;
        }

        try
        {
            BitmapSource? picture = Services.Capture.CaptureSnapshot(monitor);
            Snapshot = picture;
            _snapshotMonitor = monitor.DeviceName;
            _snapshotTakenUtc = DateTime.UtcNow;
            SnapshotMessage = picture is null
                ? "The screenshot could not be taken. You can still draw masks on the grey area."
                : "";
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not take the screenshot.", ex);
            Snapshot = null;
            SnapshotMessage = "The screenshot could not be taken. You can still draw masks on the grey area.";
        }
    }

    // ------------------------------------------------------------------ masks of the selected monitor

    public ObservableCollection<MaskItemViewModel> Masks { get; }

    /// <summary>The mask that is selected in the editor, or null.</summary>
    public MaskItemViewModel? SelectedMask
    {
        get => _selectedMask;
        set
        {
            if (ReferenceEquals(_selectedMask, value))
            {
                return;
            }

            _selectedMask = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedMask));
            OnPropertyChanged(nameof(HasNoSelectedMask));
            RequestRedraw();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasSelectedMask => _selectedMask is not null;

    public bool HasNoSelectedMask => _selectedMask is null;

    public bool HasMasks => Masks.Count > 0;

    /// <summary>Goes up by one whenever the editor has to redraw (it is bound to the editor's Revision).</summary>
    public int Revision
    {
        get => _revision;
        private set => SetProperty(ref _revision, value);
    }

    /// <summary>Tells about saved masks of monitors that are not the selected one. Empty = hidden.</summary>
    public string OtherMonitorsNote =>
        _otherMonitorMaskCount <= 0 ? ""
        : _otherMonitorMaskCount == 1 ? "1 more mask is saved for another monitor."
        : $"{_otherMonitorMaskCount} more masks are saved for other monitors.";

    /// <summary>Run by the editor when a new rectangle was drawn. The parameter is a Rect in fractions (0..1).</summary>
    public ICommand CreateMaskCommand { get; }

    /// <summary>Removes the selected mask (button and Delete key).</summary>
    public ICommand DeleteSelectedCommand { get; }

    // ------------------------------------------------------------------ desktop icons and taskbar

    /// <summary>Switch "Hide desktop icons". Shows the real state of Windows, read when the page opens.</summary>
    public bool DesktopIconsHidden
    {
        get => _desktopIconsHidden;
        set
        {
            bool ok = false;
            try
            {
                ok = Services.Desktop.SetDesktopIconsVisible(!value);
            }
            catch (Exception ex)
            {
                Log.Error("Masks page: could not change the desktop icons.", ex);
            }

            if (ok)
            {
                _desktopIconsHidden = value;
                DesktopWarning = "";
            }
            else
            {
                // Show what Windows really does now, not what was asked for.
                _desktopIconsHidden = ReadDesktopIconsHidden(_desktopIconsHidden);
                DesktopWarning = "Windows did not let ScreenCurtain change the desktop icons.";
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Switch "Auto-hide the taskbar".</summary>
    public bool TaskbarAutoHide
    {
        get => _taskbarAutoHide;
        set
        {
            bool ok = false;
            try
            {
                ok = Services.Desktop.SetTaskbarAutoHide(value);
            }
            catch (Exception ex)
            {
                Log.Error("Masks page: could not change the taskbar.", ex);
            }

            if (ok)
            {
                _taskbarAutoHide = value;
                DesktopWarning = "";
            }
            else
            {
                _taskbarAutoHide = ReadTaskbarAutoHide(_taskbarAutoHide);
                DesktopWarning = "Windows did not let ScreenCurtain change the taskbar setting.";
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Shown in the warning color when a desktop switch did not work. Empty = hidden.</summary>
    public string DesktopWarning
    {
        get => _desktopWarning;
        private set => SetProperty(ref _desktopWarning, value);
    }

    private bool ReadDesktopIconsHidden(bool fallback)
    {
        try
        {
            return !Services.Desktop.AreDesktopIconsVisible();
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not read the desktop icon state.", ex);
            return fallback;
        }
    }

    private bool ReadTaskbarAutoHide(bool fallback)
    {
        try
        {
            return Services.Desktop.IsTaskbarAutoHide();
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not read the taskbar state.", ex);
            return fallback;
        }
    }

    // ------------------------------------------------------------------ page life cycle

    protected override void OnActivated()
    {
        StartListening();
        RefreshMonitors();
        RebuildMasks();

        // The "Retake screenshot" button hides the dashboard for a moment, which can make the
        // dashboard show this page "again" right after the clean screenshot was taken.
        // Keep that fresh screenshot instead of replacing it with one that shows the dashboard.
        bool haveFreshSnapshot =
            _snapshot is not null &&
            _selectedMonitor is not null &&
            string.Equals(_snapshotMonitor, _selectedMonitor.DeviceName, StringComparison.OrdinalIgnoreCase) &&
            (DateTime.UtcNow - _snapshotTakenUtc) < TimeSpan.FromSeconds(3);
        if (!haveFreshSnapshot)
        {
            TakeScreenshot();
        }

        _desktopIconsHidden = ReadDesktopIconsHidden(false);
        _taskbarAutoHide = ReadTaskbarAutoHide(false);
        DesktopWarning = "";

        OnPropertyChanged(string.Empty);
    }

    protected override void OnDeactivated()
    {
        StopListening();

        // A screenshot of a large monitor needs a lot of memory; a new one is taken next time.
        // (The fresh one made by "Retake screenshot" is set after this and therefore survives.)
        Snapshot = null;
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        // A profile or a reset can replace every mask.
        if (section == SettingsSection.All || section == SettingsSection.Masks)
        {
            RebuildMasks();
        }

        base.OnSettingsChangedElsewhere(section);
    }

    private void StartListening()
    {
        if (_listening)
        {
            return;
        }

        try
        {
            Services.Monitors.MonitorsChanged += OnMonitorsChanged;
            Services.Engine.StateChanged += OnEngineStateChanged;
            _listening = true;
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not start watching for monitor changes.", ex);
        }
    }

    private void StopListening()
    {
        if (!_listening)
        {
            return;
        }

        _listening = false;
        try
        {
            Services.Monitors.MonitorsChanged -= OnMonitorsChanged;
            Services.Engine.StateChanged -= OnEngineStateChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not stop watching for monitor changes.", ex);
        }
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(IsDisarmed));

    /// <summary>A monitor was plugged in, unplugged or changed its resolution.</summary>
    private void OnMonitorsChanged(object? sender, EventArgs e)
    {
        MonitorInfo? before = _selectedMonitor;
        RefreshMonitors();

        if (!Equals(before, _selectedMonitor))
        {
            RebuildMasks();
            TakeScreenshot();
        }
    }

    /// <summary>Reads the connected monitors and keeps the current choice when it still exists.</summary>
    private void RefreshMonitors()
    {
        IReadOnlyList<MonitorInfo> current;
        try
        {
            current = Services.Monitors.GetMonitors();
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not list the monitors.", ex);
            current = Array.Empty<MonitorInfo>();
        }

        // Keep the same monitor (found by its Windows name); otherwise the main one.
        string wantedName = _selectedMonitor?.DeviceName ?? "";
        MonitorInfo? chosen =
            current.FirstOrDefault(m => string.Equals(m.DeviceName, wantedName, StringComparison.OrdinalIgnoreCase))
            ?? current.FirstOrDefault(m => m.IsPrimary)
            ?? current.FirstOrDefault();

        if (!Monitors.SequenceEqual(current))
        {
            _refreshingMonitors = true;
            try
            {
                Monitors.Clear();
                foreach (MonitorInfo monitor in current)
                {
                    Monitors.Add(monitor);
                }
            }
            finally
            {
                _refreshingMonitors = false;
            }
        }

        _selectedMonitor = chosen;
        OnPropertyChanged(nameof(SelectedMonitor));
        OnPropertyChanged(nameof(MonitorAspectRatio));
    }

    // ------------------------------------------------------------------ building and changing the masks

    /// <summary>
    /// True when the saved mask is on this monitor. A mask without a monitor name (possible in a
    /// hand-edited settings file) counts for the main monitor, the same way the rest of the app treats it.
    /// </summary>
    private static bool BelongsTo(MaskRegion region, MonitorInfo monitor) =>
        string.IsNullOrWhiteSpace(region.Monitor)
            ? monitor.IsPrimary
            : string.Equals(region.Monitor, monitor.DeviceName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Fills the list with the saved masks of the selected monitor (keeps the selection if possible).</summary>
    private void RebuildMasks()
    {
        string? selectedId = _selectedMask?.Id;
        MaskItemViewModel? reselect = null;
        int others = 0;

        try
        {
            Masks.Clear();
            MonitorInfo? monitor = _selectedMonitor;

            foreach (MaskRegion region in Settings.Masks.Regions.ToList())
            {
                if (region is null)
                {
                    continue;
                }

                if (monitor is null || !BelongsTo(region, monitor))
                {
                    others++;
                    continue;
                }

                var item = new MaskItemViewModel(this, region);
                Masks.Add(item);
                if (item.Id == selectedId)
                {
                    reselect = item;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not list the masks.", ex);
        }

        _otherMonitorMaskCount = others;
        OnPropertyChanged(nameof(OtherMonitorsNote));
        OnPropertyChanged(nameof(HasMasks));

        _selectedMask = null; // force the notifications below even when the new value is null too
        SelectedMask = reselect;
        OnPropertyChanged(nameof(SelectedMask));
        OnPropertyChanged(nameof(HasSelectedMask));
        OnPropertyChanged(nameof(HasNoSelectedMask));
        RequestRedraw();
    }

    /// <summary>Asks the editor to draw itself again.</summary>
    internal void RequestRedraw()
    {
        Revision = _revision == int.MaxValue ? 0 : _revision + 1;
    }

    /// <summary>Called by a mask item: copies the item into the saved mask and applies it everywhere.</summary>
    internal void WriteMask(MaskItemViewModel item)
    {
        try
        {
            MaskRegion? region = Settings.Masks.Regions.FirstOrDefault(r => r is not null && r.Id == item.Id);
            if (region is null)
            {
                // The saved list was replaced behind our back (profile, reset): show what is really there.
                RebuildMasks();
                return;
            }

            region.X = item.X;
            region.Y = item.Y;
            region.Width = item.Width;
            region.Height = item.Height;
            region.Style = item.Style;
            region.ImagePath = item.ImagePath;
            region.Enabled = item.Enabled;

            Services.Settings.NotifyChanged(SettingsSection.Masks, this);
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not save the mask.", ex);
        }

        RequestRedraw();
    }

    /// <summary>Adds a mask on the selected monitor. <paramref name="fraction"/> is in fractions (0..1) of the picture.</summary>
    private void CreateMask(Rect fraction)
    {
        MonitorInfo? monitor = _selectedMonitor;
        if (monitor is null || fraction.IsEmpty || double.IsNaN(fraction.Width) || double.IsNaN(fraction.Height))
        {
            return;
        }

        try
        {
            double width = Math.Clamp(fraction.Width, MaskItemViewModel.MinimumSize, 1);
            double height = Math.Clamp(fraction.Height, MaskItemViewModel.MinimumSize, 1);

            var region = new MaskRegion
            {
                Monitor = monitor.DeviceName,
                Width = width,
                Height = height,
                X = Math.Clamp(fraction.X, 0, 1 - width),
                Y = Math.Clamp(fraction.Y, 0, 1 - height),
                Style = MaskStyle.Black,
                Enabled = true
            };

            Settings.Masks.Regions.Add(region);

            var item = new MaskItemViewModel(this, region);
            Masks.Add(item);
            OnPropertyChanged(nameof(HasMasks));
            SelectedMask = item;

            Services.Settings.NotifyChanged(SettingsSection.Masks, this);
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not add the mask.", ex);
        }

        RequestRedraw();
    }

    private void DeleteSelected()
    {
        MaskItemViewModel? item = _selectedMask;
        if (item is null)
        {
            return;
        }

        try
        {
            Settings.Masks.Regions.RemoveAll(r => r is null || r.Id == item.Id);
            Masks.Remove(item);
            OnPropertyChanged(nameof(HasMasks));
            SelectedMask = null;

            Services.Settings.NotifyChanged(SettingsSection.Masks, this);
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not delete the mask.", ex);
        }

        RequestRedraw();
    }

    /// <summary>Removes every mask of the selected monitor (the view asks "are you sure?" first).</summary>
    public void RemoveAllOnSelectedMonitor()
    {
        MonitorInfo? monitor = _selectedMonitor;
        if (monitor is null)
        {
            return;
        }

        try
        {
            Settings.Masks.Regions.RemoveAll(r => r is null || BelongsTo(r, monitor));
            Masks.Clear();
            OnPropertyChanged(nameof(HasMasks));
            SelectedMask = null;

            Services.Settings.NotifyChanged(SettingsSection.Masks, this);
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not remove the masks.", ex);
        }

        RequestRedraw();
    }
}
