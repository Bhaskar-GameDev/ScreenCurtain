using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The Monitors page: which monitors the Mode 1 curtain covers, which monitor Mode 2 mirrors,
/// and the settings of the Share Window. Every change is applied and saved at once.
/// </summary>
public sealed class MonitorsPageViewModel : PageViewModel
{
    private const string SizeKeyMonitor = "monitor";
    private const string SizeKeyCustom = "custom";

    /// <summary>The fixed picture sizes offered for the Share Window.</summary>
    private static readonly (int Width, int Height)[] PresetSizes =
    {
        (1280, 720),
        (1920, 1080),
        (2560, 1440)
    };

    private bool _subscribed;

    private IReadOnlyList<MonitorDiagramItem> _diagramItems = Array.Empty<MonitorDiagramItem>();
    private IReadOnlyList<MirrorChoice> _mirrorChoices = Array.Empty<MirrorChoice>();
    private IReadOnlyList<PictureSizeChoice> _sizeChoices = Array.Empty<PictureSizeChoice>();
    private IReadOnlyList<FrameRateChoice> _frameRateChoices = Array.Empty<FrameRateChoice>();
    private string _coverSummary = "";

    public MonitorsPageViewModel(AppServices services)
        : base(services, "Monitors", "")
    {
        ToggleMonitorCommand = new RelayCommand<string>(ToggleMonitor);
        Subscribe();
    }

    // ------------------------------------------------------------------ diagram and Mode 1 choice

    /// <summary>The monitors for the diagram. A new list is put here whenever something changed.</summary>
    public IReadOnlyList<MonitorDiagramItem> DiagramItems => _diagramItems;

    /// <summary>Runs when a monitor in the diagram is clicked (the parameter is its Windows device name).</summary>
    public RelayCommand<string> ToggleMonitorCommand { get; }

    /// <summary>One sentence saying which monitors the curtain covers right now.</summary>
    public string CoverSummary => _coverSummary;

    public bool CoverAllMonitors
    {
        get => Settings.Monitors.CoverAllMonitors;
        set
        {
            MonitorSettings choice = Settings.Monitors;
            if (choice.CoverAllMonitors == value)
            {
                return;
            }

            if (!value)
            {
                // Switching "all" off starts with every monitor ticked; the user then unticks in the diagram.
                List<string> connected = GetMonitors().Select(m => m.DeviceName).ToList();
                bool anySelectedConnected = choice.SelectedMonitors
                    .Any(name => connected.Contains(name, StringComparer.OrdinalIgnoreCase));

                if (!anySelectedConnected)
                {
                    choice.SelectedMonitors = connected;
                }
            }

            choice.CoverAllMonitors = value;
            CommitMonitors();
        }
    }

    /// <summary>
    /// Ticks or unticks one monitor for the Mode 1 curtain (same rule as the old tray menu):
    /// from "all monitors" a click unticks that one; unticking the last one goes back to "all".
    /// </summary>
    private void ToggleMonitor(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return;
        }

        try
        {
            MonitorSettings choice = Settings.Monitors;
            List<string> connected = GetMonitors().Select(m => m.DeviceName).ToList();

            // "All" also applies when nothing usable is selected (the curtain then covers everything).
            bool effectivelyAll = choice.CoverAllMonitors ||
                !choice.SelectedMonitors.Any(name => connected.Contains(name, StringComparer.OrdinalIgnoreCase));

            if (effectivelyAll)
            {
                List<string> others = connected
                    .Where(name => !string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (others.Count == 0)
                {
                    return; // the only monitor cannot be unticked: the curtain would cover nothing
                }

                choice.CoverAllMonitors = false;
                choice.SelectedMonitors = others;
            }
            else
            {
                int removed = choice.SelectedMonitors.RemoveAll(
                    name => string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase));

                if (removed == 0)
                {
                    choice.SelectedMonitors.Add(deviceName); // it was unticked: tick it

                    // Every connected monitor is ticked again: that is "all", which also covers
                    // a monitor that gets plugged in later (the safer choice).
                    if (connected.All(name => choice.SelectedMonitors.Contains(name, StringComparer.OrdinalIgnoreCase)))
                    {
                        choice.CoverAllMonitors = true;
                    }
                }
                else if (!choice.SelectedMonitors.Any(name => connected.Contains(name, StringComparer.OrdinalIgnoreCase)))
                {
                    choice.CoverAllMonitors = true; // an empty choice would cover nothing, so go back to "all"
                }
            }

            CommitMonitors();
        }
        catch (Exception ex)
        {
            Log.Error("Could not change the monitor choice.", ex);
        }
    }

    private void CommitMonitors()
    {
        Services.Settings.NotifyChanged(SettingsSection.Monitors, this);
        RefreshAll();
    }

    // ------------------------------------------------------------------ Mode 2 mirror monitor

    public IReadOnlyList<MirrorChoice> MirrorChoices => _mirrorChoices;

    /// <summary>Windows device name of the monitor Mode 2 mirrors; "" = the main monitor.</summary>
    public string MirrorMonitor
    {
        get => Settings.Monitors.MirrorMonitor ?? "";
        set
        {
            // A list clears its selection for a moment while its entries are replaced: not a user choice.
            if (value is null)
            {
                return;
            }

            if (string.Equals(value, Settings.Monitors.MirrorMonitor, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Settings.Monitors.MirrorMonitor = value;
            Services.Settings.NotifyChanged(SettingsSection.Monitors, this);
            FollowMonitorSize();

            // Not the mirror list itself: it must not be replaced while it is reporting its own selection.
            RefreshAll(keepMirrorChoices: true);
        }
    }

    // ------------------------------------------------------------------ Share Window

    public IReadOnlyList<PictureSizeChoice> PictureSizeChoices => _sizeChoices;

    /// <summary>The key of the selected picture size entry ("1280x720", "monitor", "custom").</summary>
    public string PictureSize
    {
        get => CurrentSizeKey(GetMirrorMonitor());
        set
        {
            if (string.IsNullOrEmpty(value) || value == SizeKeyCustom)
            {
                return;
            }

            try
            {
                ShareWindowSettings share = Settings.ShareWindow;
                int width;
                int height;

                bool followMonitor;

                if (value == SizeKeyMonitor)
                {
                    // Saved as a switch, so the picture still follows the monitor after a restart.
                    followMonitor = true;

                    MonitorInfo? mirror = GetMirrorMonitor();
                    width = mirror?.Width ?? share.Width;
                    height = mirror?.Height ?? share.Height;
                }
                else if (TryParseSizeKey(value, out width, out height))
                {
                    followMonitor = false;
                }
                else
                {
                    return;
                }

                if (share.Width != width || share.Height != height || share.MatchMonitorSize != followMonitor)
                {
                    share.MatchMonitorSize = followMonitor;

                    // The width and height are kept in step as well, so everything that reads
                    // them (and the settings file) shows the size that is really used.
                    share.Width = Math.Clamp(width, 320, 7680);
                    share.Height = Math.Clamp(height, 180, 4320);
                    Commit(SettingsSection.ShareWindow);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not change the Share Window picture size.", ex);
            }
        }
    }

    public IReadOnlyList<FrameRateChoice> FrameRateChoices => _frameRateChoices;

    public int FramesPerSecond
    {
        get => Settings.ShareWindow.FramesPerSecond;
        set
        {
            if (value <= 0 || Settings.ShareWindow.FramesPerSecond == value)
            {
                return;
            }

            Settings.ShareWindow.FramesPerSecond = value;
            Commit(SettingsSection.ShareWindow);
        }
    }

    public bool ShowCursor
    {
        get => Settings.ShareWindow.ShowCursor;
        set
        {
            if (Settings.ShareWindow.ShowCursor == value)
            {
                return;
            }

            Settings.ShareWindow.ShowCursor = value;
            Commit(SettingsSection.ShareWindow);
        }
    }

    public bool KeepBehindOtherWindows
    {
        get => Settings.ShareWindow.KeepBehindOtherWindows;
        set
        {
            if (Settings.ShareWindow.KeepBehindOtherWindows == value)
            {
                return;
            }

            Settings.ShareWindow.KeepBehindOtherWindows = value;
            Commit(SettingsSection.ShareWindow);
        }
    }

    public bool ShowCurtainNotice
    {
        get => Settings.ShareWindow.ShowCurtainNotice;
        set
        {
            if (Settings.ShareWindow.ShowCurtainNotice == value)
            {
                return;
            }

            Settings.ShareWindow.ShowCurtainNotice = value;
            Commit(SettingsSection.ShareWindow);
        }
    }

    private static string SizeKey(int width, int height) =>
        width.ToString(CultureInfo.InvariantCulture) + "x" + height.ToString(CultureInfo.InvariantCulture);

    private static bool TryParseSizeKey(string key, out int width, out int height)
    {
        width = 0;
        height = 0;

        string[] parts = key.Split('x');
        return parts.Length == 2
               && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out width)
               && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out height)
               && width > 0
               && height > 0;
    }

    private static bool IsPresetSize(int width, int height) =>
        PresetSizes.Any(p => p.Width == width && p.Height == height);

    /// <summary>Which list entry stands for the saved width and height.</summary>
    private string CurrentSizeKey(MonitorInfo? mirror)
    {
        ShareWindowSettings share = Settings.ShareWindow;
        bool isMonitorSize = mirror is not null && mirror.Width == share.Width && mirror.Height == share.Height;

        // The saved switch decides, so the choice survives a restart and an unplugged monitor.
        if (share.MatchMonitorSize)
        {
            return SizeKeyMonitor;
        }

        if (IsPresetSize(share.Width, share.Height))
        {
            return SizeKey(share.Width, share.Height);
        }

        return isMonitorSize ? SizeKeyMonitor : SizeKeyCustom;
    }

    /// <summary>
    /// After "Same as the mirrored monitor" was chosen: keeps the picture size equal to the
    /// mirrored monitor when that monitor changes (another one chosen, new resolution).
    /// </summary>
    private void FollowMonitorSize()
    {
        if (!Settings.ShareWindow.MatchMonitorSize)
        {
            return;
        }

        MonitorInfo? mirror = GetMirrorMonitor();
        if (mirror is null)
        {
            return;
        }

        ShareWindowSettings share = Settings.ShareWindow;
        if (share.Width != mirror.Width || share.Height != mirror.Height)
        {
            share.Width = mirror.Width;
            share.Height = mirror.Height;
            Services.Settings.NotifyChanged(SettingsSection.ShareWindow, this);
        }
    }

    // ------------------------------------------------------------------ refreshing

    protected override void OnActivated()
    {
        Subscribe();
        RefreshAll();
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        if (section != SettingsSection.All &&
            section != SettingsSection.Monitors &&
            section != SettingsSection.ShareWindow)
        {
            return;
        }

        // Somebody else (a profile, a reset) replaced the settings: if the new ones say
        // "same as the mirrored monitor", bring the saved width and height back in line.
        PageGuard.Run(FollowMonitorSize, "check the Share Window picture size");

        RefreshAll();
    }

    /// <summary>Starts listening for monitors being plugged in or changed. Safe to call more than once.</summary>
    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        try
        {
            Services.Monitors.MonitorsChanged -= OnMonitorsChanged;
            Services.Monitors.MonitorsChanged += OnMonitorsChanged;
            _subscribed = true;
        }
        catch (Exception ex)
        {
            Log.Warn("Monitors page: could not listen to the monitor service yet (" + ex.Message + ").");
        }
    }

    private void OnMonitorsChanged(object? sender, EventArgs e)
    {
        PageGuard.Run(FollowMonitorSize, "follow the size of the mirrored monitor");
        RefreshAll();
    }

    private IReadOnlyList<MonitorInfo> GetMonitors() =>
        PageGuard.Read(() => Services.Monitors.GetMonitors(), Array.Empty<MonitorInfo>(), "the monitors");

    private MonitorInfo? GetMirrorMonitor() =>
        PageGuard.Read(() => Services.Monitors.GetMirrorMonitor(Settings.Monitors), null, "the mirrored monitor");

    /// <summary>Re-reads the monitors and the settings and rebuilds everything the page shows.</summary>
    private void RefreshAll(bool keepMirrorChoices = false)
    {
        try
        {
            MonitorSettings choice = Settings.Monitors;
            IReadOnlyList<MonitorInfo> monitors = GetMonitors();
            IReadOnlyList<MonitorInfo> covered = PageGuard.Read(
                () => Services.Monitors.GetCoveredMonitors(choice), monitors, "the covered monitors");
            MonitorInfo? mirror = GetMirrorMonitor();

            // ----- diagram -----
            List<MonitorDiagramItem> diagram = monitors
                .Select(m => new MonitorDiagramItem(
                    m.DeviceName,
                    m.Number,
                    m.X,
                    m.Y,
                    m.Width,
                    m.Height,
                    m.IsPrimary,
                    IsCovered: covered.Any(c => SameDevice(c.DeviceName, m.DeviceName)),
                    IsMirror: mirror is not null && SameDevice(mirror.DeviceName, m.DeviceName)))
                .ToList();

            // Lists are only replaced when their content really changed, so open lists keep their selection.
            if (!diagram.SequenceEqual(_diagramItems))
            {
                _diagramItems = diagram;
            }

            _coverSummary = BuildCoverSummary(choice, monitors, covered);

            // ----- mirror monitor list -----
            if (!keepMirrorChoices)
            {
                List<MirrorChoice> mirrorChoices = BuildMirrorChoices(choice, monitors);
                if (!mirrorChoices.SequenceEqual(_mirrorChoices))
                {
                    _mirrorChoices = mirrorChoices;
                }
            }

            // ----- Share Window lists -----
            List<PictureSizeChoice> sizeChoices = BuildSizeChoices(mirror);
            if (!sizeChoices.SequenceEqual(_sizeChoices))
            {
                _sizeChoices = sizeChoices;
            }

            List<FrameRateChoice> frameRates = BuildFrameRateChoices();
            if (!frameRates.SequenceEqual(_frameRateChoices))
            {
                _frameRateChoices = frameRates;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not refresh the Monitors page.", ex);
        }

        OnPropertyChanged(string.Empty);

        // Once more for the selections, so they are read AFTER their lists were replaced.
        OnPropertyChanged(nameof(MirrorMonitor));
        OnPropertyChanged(nameof(PictureSize));
        OnPropertyChanged(nameof(FramesPerSecond));
    }

    private static bool SameDevice(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string BuildCoverSummary(
        MonitorSettings choice,
        IReadOnlyList<MonitorInfo> monitors,
        IReadOnlyList<MonitorInfo> covered)
    {
        if (monitors.Count == 0)
        {
            return "No monitor was found.";
        }

        if (choice.CoverAllMonitors)
        {
            return "The Mode 1 curtain covers every monitor, also one you plug in later.";
        }

        bool anySelectedConnected = monitors.Any(
            m => choice.SelectedMonitors.Contains(m.DeviceName, StringComparer.OrdinalIgnoreCase));
        if (!anySelectedConnected)
        {
            return "None of the chosen monitors is connected, so the Mode 1 curtain covers every monitor to be safe.";
        }

        string numbers = string.Join(", ", covered.Select(m => m.Number.ToString(CultureInfo.CurrentCulture)));
        return covered.Count == 1
            ? $"The Mode 1 curtain covers only monitor {numbers}."
            : $"The Mode 1 curtain covers monitors {numbers}.";
    }

    private static List<MirrorChoice> BuildMirrorChoices(MonitorSettings choice, IReadOnlyList<MonitorInfo> monitors)
    {
        var choices = new List<MirrorChoice> { new("", "Main monitor (automatic)") };
        choices.AddRange(monitors.Select(m => new MirrorChoice(m.DeviceName, m.DisplayName)));

        // The saved monitor is unplugged: keep it visible in the list so the selection is not blank.
        string saved = choice.MirrorMonitor ?? "";
        if (saved.Length > 0 && !monitors.Any(m => SameDevice(m.DeviceName, saved)))
        {
            choices.Add(new MirrorChoice(saved, "Saved monitor (not connected, the main monitor is used)"));
        }

        return choices;
    }

    private List<PictureSizeChoice> BuildSizeChoices(MonitorInfo? mirror)
    {
        var choices = new List<PictureSizeChoice>();
        foreach ((int width, int height) in PresetSizes)
        {
            choices.Add(new PictureSizeChoice(SizeKey(width, height), $"{width} x {height}"));
        }

        choices.Add(new PictureSizeChoice(
            SizeKeyMonitor,
            mirror is null
                ? "Same as the mirrored monitor"
                : $"Same as the mirrored monitor ({mirror.Width} x {mirror.Height})"));

        // A size typed into the settings file by hand: show it instead of an empty box.
        if (CurrentSizeKey(mirror) == SizeKeyCustom)
        {
            ShareWindowSettings share = Settings.ShareWindow;
            choices.Add(new PictureSizeChoice(SizeKeyCustom, $"Custom ({share.Width} x {share.Height})"));
        }

        return choices;
    }

    private List<FrameRateChoice> BuildFrameRateChoices()
    {
        var choices = new List<FrameRateChoice>
        {
            new(15, "15 (uses the least processor power)"),
            new(30, "30 (recommended)"),
            new(60, "60 (smoothest)")
        };

        int current = Settings.ShareWindow.FramesPerSecond;
        if (choices.All(c => c.Value != current))
        {
            choices.Add(new FrameRateChoice(current, current.ToString(CultureInfo.CurrentCulture) + " (custom)"));
        }

        return choices;
    }
}
