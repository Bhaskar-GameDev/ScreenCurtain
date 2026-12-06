using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using ScreenCurtain.Interop;
using ScreenCurtain.Models;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace ScreenCurtain.Services;

/// <summary>
/// The icon near the clock: green while the screen is visible, red while the curtain is on.
/// Right-click it for the quick menu, double-click it for the dashboard. It also shows the
/// short pop-up messages of the app (this is the app's <see cref="IUserNotifier"/>).
/// </summary>
public sealed class TrayService : IUserNotifier, IStartable, IDisposable
{
    private const string Trigger = "Tray";
    private const string AppName = "ScreenCurtain";

    private readonly AppServices _services;

    // Messages that arrive before the icon exists are kept and shown as soon as it does.
    private readonly List<(string Title, string Text, bool IsWarning)> _pending = new();

    private WinForms.NotifyIcon? _notifyIcon;
    private WinForms.ContextMenuStrip? _menu;
    private Drawing.Icon? _visibleIcon;
    private Drawing.Icon? _curtainIcon;
    private Drawing.Font? _boldFont;
    private bool _subscribed;
    private bool _disposed;

    public TrayService(AppServices services)
    {
        _services = services;
    }

    public void Start()
    {
        if (_disposed || _notifyIcon is not null)
        {
            return;
        }

        try
        {
            _visibleIcon = CreateIcon(Drawing.Color.FromArgb(34, 177, 76), drawBar: false);
            _curtainIcon = CreateIcon(Drawing.Color.FromArgb(220, 38, 38), drawBar: true);

            _menu = new WinForms.ContextMenuStrip();
            _menu.Opening += OnMenuOpening; // rebuilt every time it opens, so it always shows the current state

            _notifyIcon = new WinForms.NotifyIcon
            {
                ContextMenuStrip = _menu
            };
            _notifyIcon.DoubleClick += OnIconDoubleClick;

            UpdateIcon();
            _notifyIcon.Visible = true;
        }
        catch (Exception ex)
        {
            Log.Error("The tray icon could not be created.", ex);

            // Without a tray icon the dashboard is the only way to reach the app: open it once start-up is done.
            Defer(() => _services.Dashboard.Show());
        }

        _services.Engine.StateChanged += OnEngineStateChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _subscribed = true;

        ShowStartMessages();
    }

    // ------------------------------------------------------------------ icon and tool tip

    private void OnEngineStateChanged(object? sender, EventArgs e) => UpdateIcon();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        // The tool tip shows the toggle hotkey and the mode.
        if (e.Section is SettingsSection.All or SettingsSection.Hotkeys or SettingsSection.Mode)
        {
            UpdateIcon();
        }
    }

    private void UpdateIcon()
    {
        try
        {
            WinForms.NotifyIcon? icon = _notifyIcon;
            if (icon is null || _disposed)
            {
                return;
            }

            bool on = _services.Engine.IsCurtainOn;
            icon.Icon = on ? _curtainIcon : _visibleIcon;

            string text = on ? "ScreenCurtain: CURTAIN ON" : "ScreenCurtain: screen visible";
            string hotkey = _services.Settings.Current.Hotkeys.ToggleCurtain;
            if (!string.IsNullOrWhiteSpace(hotkey))
            {
                text += $" ({hotkey})";
            }

            // Windows limits tray tool tips; stay safely below the limit.
            icon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the tray icon.", ex);
        }
    }

    private void OnIconDoubleClick(object? sender, EventArgs e)
    {
        Defer(() => _services.Dashboard.Show());
    }

    // ------------------------------------------------------------------ messages (IUserNotifier)

    /// <summary>Shows a short pop-up message near the clock. Never throws.</summary>
    public void Notify(string title, string text, bool isWarning = false)
    {
        try
        {
            if (_disposed || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            // The tray icon belongs to the main (UI) thread: hop over if called from elsewhere.
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() => Notify(title, text, isWarning)));
                return;
            }

            if (_notifyIcon is null)
            {
                if (_pending.Count < 5)
                {
                    _pending.Add((title, text, isWarning));
                }
                return;
            }

            ShowBalloon(title, text, isWarning);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show a tray message.", ex);
        }
    }

    private void ShowBalloon(string? title, string text, bool isWarning)
    {
        WinForms.NotifyIcon? icon = _notifyIcon;
        if (icon is null)
        {
            return;
        }

        string safeTitle = string.IsNullOrWhiteSpace(title) ? AppName : title.Trim();
        if (safeTitle.Length > 60)
        {
            safeTitle = safeTitle.Substring(0, 60);
        }

        string safeText = text.Trim();
        if (safeText.Length > 250)
        {
            safeText = safeText.Substring(0, 247) + "...";
        }

        // Also keep it in the log: Windows may hide pop-ups (for example while Do Not Disturb is on).
        if (isWarning)
        {
            Log.Warn($"Message: {safeTitle}: {safeText}");
        }
        else
        {
            Log.Info($"Message: {safeTitle}: {safeText}");
        }

        icon.ShowBalloonTip(5000, safeTitle, safeText,
            isWarning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
    }

    private void ShowStartMessages()
    {
        try
        {
            if (_notifyIcon is null)
            {
                return;
            }

            if (_pending.Count > 0)
            {
                // Something went wrong during start-up (for example an unreadable settings file):
                // that is more important than the "is running" hint.
                foreach ((string title, string text, bool isWarning) in _pending)
                {
                    ShowBalloon(title, text, isWarning);
                }
                _pending.Clear();
                return;
            }

            string hotkey = _services.Settings.Current.Hotkeys.ToggleCurtain;
            string hint = string.IsNullOrWhiteSpace(hotkey)
                ? "Right-click this icon to hide your screen or to open the dashboard."
                : $"Press {hotkey} to hide or show your screen. Right-click this icon for more.";

            ShowBalloon("ScreenCurtain is running", hint, isWarning: false);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the start-up message.", ex);
        }
    }

    // ------------------------------------------------------------------ menu

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        WinForms.ContextMenuStrip? menu = _menu;
        if (menu is null)
        {
            e.Cancel = true;
            return;
        }

        try
        {
            ClearMenu(menu);
            BuildMenu(menu);
        }
        catch (Exception ex)
        {
            Log.Error("Could not build the tray menu.", ex);
        }

        e.Cancel = menu.Items.Count == 0;
    }

    private void BuildMenu(WinForms.ContextMenuStrip menu)
    {
        AppSettings settings = _services.Settings.Current;
        ICurtainEngine engine = _services.Engine;

        // ----- Drop / lift (bold, with the hotkey shown at the right) -----
        WinForms.ToolStripMenuItem toggle = Item(
            engine.IsCurtainOn ? "Lift curtain (show screen)" : "Drop curtain (hide screen)",
            () => _services.Engine.ToggleCurtain(Trigger));
        try
        {
            _boldFont ??= new Drawing.Font(toggle.Font, Drawing.FontStyle.Bold);
            toggle.Font = _boldFont;
        }
        catch (Exception ex)
        {
            Log.Error("Could not make the tray menu entry bold (not serious).", ex);
        }
        if (!string.IsNullOrWhiteSpace(settings.Hotkeys.ToggleCurtain))
        {
            toggle.ShortcutKeyDisplayString = settings.Hotkeys.ToggleCurtain;
        }
        menu.Items.Add(toggle);

        menu.Items.Add(new WinForms.ToolStripSeparator());

        // ----- Mode -----
        var mode = new WinForms.ToolStripMenuItem("Mode");
        mode.DropDownItems.Add(CheckItem("Mode 1: Full Curtain", engine.Mode == CurtainMode.FullCurtain,
            () => _services.Engine.SetMode(CurtainMode.FullCurtain, Trigger)));
        mode.DropDownItems.Add(CheckItem("Mode 2: Viewer-Only", engine.Mode == CurtainMode.ViewerOnly,
            () => _services.Engine.SetMode(CurtainMode.ViewerOnly, Trigger)));
        menu.Items.Add(mode);

        // ----- Cover -----
        CoverType coverType = settings.Cover.Type;
        var cover = new WinForms.ToolStripMenuItem("Cover");
        cover.DropDownItems.Add(CheckItem("Solid color", coverType == CoverType.Solid,
            () => SetCoverType(CoverType.Solid)));

        if (settings.Cover.ImagePresets.Count > 0)
        {
            cover.DropDownItems.Add(CheckItem("Image", coverType == CoverType.Image,
                () => SetCoverType(CoverType.Image)));
        }
        else
        {
            // Nothing to show yet: images are added on the Cover page of the dashboard.
            WinForms.ToolStripMenuItem noImage = CheckItem("Image (none saved yet)", coverType == CoverType.Image, () => { });
            noImage.Enabled = false;
            cover.DropDownItems.Add(noImage);
        }

        cover.DropDownItems.Add(CheckItem("Blur", coverType == CoverType.Blur,
            () => SetCoverType(CoverType.Blur)));
        cover.DropDownItems.Add(CheckItem("Freeze frame", coverType == CoverType.Freeze,
            () => SetCoverType(CoverType.Freeze)));
        menu.Items.Add(cover);

        // ----- Profile -----
        var profile = new WinForms.ToolStripMenuItem("Profile");
        IReadOnlyList<string> names = GetProfileNames();
        if (names.Count == 0)
        {
            var none = new WinForms.ToolStripMenuItem("(no profiles yet)");
            none.Enabled = false;
            profile.DropDownItems.Add(none);
        }
        else
        {
            string active = settings.General.ActiveProfile;
            foreach (string name in names)
            {
                string captured = name;
                bool isActive = string.Equals(name, active, StringComparison.OrdinalIgnoreCase);

                // "&" has a special meaning in menus; doubling it shows a normal "&".
                profile.DropDownItems.Add(CheckItem(name.Replace("&", "&&"), isActive, () => ApplyProfile(captured)));
            }
        }
        menu.Items.Add(profile);

        menu.Items.Add(new WinForms.ToolStripSeparator());

        // ----- Armed -----
        menu.Items.Add(CheckItem("Armed (automatic features on)", engine.IsArmed,
            () => _services.Engine.SetArmed(!_services.Engine.IsArmed, Trigger)));

        menu.Items.Add(new WinForms.ToolStripSeparator());

        menu.Items.Add(Item("Open dashboard", () => _services.Dashboard.Show()));
        menu.Items.Add(Item("Exit", () => _services.RequestExit()));
    }

    private IReadOnlyList<string> GetProfileNames()
    {
        try
        {
            return _services.Profiles.GetNames() ?? Array.Empty<string>();
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the list of profiles.", ex);
            return Array.Empty<string>();
        }
    }

    private WinForms.ToolStripMenuItem Item(string text, Action onClick)
    {
        var item = new WinForms.ToolStripMenuItem(text);
        item.Click += (_, _) => Defer(onClick);
        return item;
    }

    private WinForms.ToolStripMenuItem CheckItem(string text, bool isChecked, Action onClick)
    {
        WinForms.ToolStripMenuItem item = Item(text, onClick);
        item.Checked = isChecked;
        return item;
    }

    /// <summary>
    /// Runs a menu action a moment later, after the menu has closed. That way the menu is not
    /// part of a blurred or frozen cover, and "Exit" does not tear the menu down while it is still in use.
    /// </summary>
    private void Defer(Action action)
    {
        void Run()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("A tray action failed.", ex);
            }
        }

        try
        {
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                Run();
            }
            else
            {
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Run));
            }
        }
        catch (Exception ex)
        {
            Log.Error("A tray action could not be started.", ex);
        }
    }

    private static void ClearMenu(WinForms.ContextMenuStrip menu)
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--)
        {
            WinForms.ToolStripItem item = menu.Items[i];
            menu.Items.RemoveAt(i);
            item.Dispose();
        }
    }

    // ------------------------------------------------------------------ menu actions

    private void SetCoverType(CoverType type)
    {
        CoverSettings cover = _services.Settings.Current.Cover;
        if (cover.Type == type)
        {
            return;
        }

        cover.Type = type;
        _services.Settings.NotifyChanged(SettingsSection.Cover, this);
    }

    private void ApplyProfile(string name)
    {
        if (!_services.Profiles.Apply(name, out string? error))
        {
            Notify("Profile not applied",
                string.IsNullOrWhiteSpace(error) ? $"The profile \"{name}\" could not be applied." : error,
                isWarning: true);
        }
    }

    // ------------------------------------------------------------------ icon drawing

    /// <summary>Draws the tray icon in code, so the project needs no separate .ico files.</summary>
    private static Drawing.Icon CreateIcon(Drawing.Color fill, bool drawBar)
    {
        using var bitmap = new Drawing.Bitmap(32, 32, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            using var brush = new Drawing.SolidBrush(fill);
            g.FillEllipse(brush, 2, 2, 28, 28);

            using var outline = new Drawing.Pen(Drawing.Color.FromArgb(235, 255, 255, 255), 2f);
            g.DrawEllipse(outline, 2, 2, 28, 28);

            if (drawBar)
            {
                // A white bar on the red icon, so the two states differ by shape as well as color.
                using var bar = new Drawing.SolidBrush(Drawing.Color.White);
                g.FillRectangle(bar, 8, 13, 16, 6);
            }
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using Drawing.Icon temporary = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temporary.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    // ------------------------------------------------------------------ clean-up

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (_subscribed)
            {
                _services.Engine.StateChanged -= OnEngineStateChanged;
                _services.Settings.Changed -= OnSettingsChanged;
                _subscribed = false;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not detach the tray icon from the app.", ex);
        }

        try
        {
            if (_notifyIcon is not null)
            {
                _notifyIcon.DoubleClick -= OnIconDoubleClick;
                _notifyIcon.Visible = false; // otherwise a dead icon stays in the tray until the mouse passes over it
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }

            if (_menu is not null)
            {
                _menu.Opening -= OnMenuOpening;
                ClearMenu(_menu);
                _menu.Dispose();
                _menu = null;
            }

            _visibleIcon?.Dispose();
            _curtainIcon?.Dispose();
            _boldFont?.Dispose();
            _visibleIcon = null;
            _curtainIcon = null;
            _boldFont = null;
        }
        catch (Exception ex)
        {
            Log.Error("Could not remove the tray icon cleanly.", ex);
        }
    }
}
