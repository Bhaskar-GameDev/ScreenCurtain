using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ScreenCurtain.Models;
using ScreenCurtain.Services;
using ScreenCurtain.Services.Capture;

namespace ScreenCurtain.Controls;

/// <summary>
/// Shows how the current cover (including the text message) looks when the curtain is on,
/// whether or not it is on right now (Cover page). It follows every settings change live.
/// For the Blur and Freeze covers it uses a screenshot taken when the page opens.
/// </summary>
public partial class CoverPreview : UserControl
{
    /// <summary>The screenshot is shrunk to this width: plenty for a preview.</summary>
    private const int ScreenshotWidth = 1280;

    private AppServices? _services;
    private bool _attached;
    private bool _capturing;
    private CoverType _lastType;

    public CoverPreview()
    {
        InitializeComponent();

        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        if (_attached)
        {
            return;
        }

        try
        {
            AppServices services = App.Services;
            services.Settings.Changed += OnSettingsChanged;
            _lastType = services.Settings.Current.Cover.Type;
            _services = services;
            _attached = true;
        }
        catch (Exception ex)
        {
            // For example in a design tool, where the app's services do not exist.
            Log.Error("The cover preview could not start.", ex);
            return;
        }

        RefreshSnapshot();
    }

    private void Detach()
    {
        if (!_attached)
        {
            return;
        }

        _attached = false;

        try
        {
            if (_services is not null)
            {
                _services.Settings.Changed -= OnSettingsChanged;
            }

            Cover.Snapshot = null; // free the screenshot while the page is not shown
        }
        catch (Exception ex)
        {
            Log.Error("The cover preview could not stop cleanly.", ex);
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (!_attached || _services is null)
        {
            return;
        }

        try
        {
            // The cover itself (color, image, text, blur strength) redraws on its own.
            // Only the screenshot needs attention here.
            bool refresh = e.Affects(SettingsSection.Monitors) || e.Affects(SettingsSection.Mode);

            if (e.Affects(SettingsSection.Cover))
            {
                CoverType type = _services.Settings.Current.Cover.Type;
                bool usesSnapshot = type is CoverType.Blur or CoverType.Freeze;
                bool usedSnapshot = _lastType is CoverType.Blur or CoverType.Freeze;
                _lastType = type;

                if (usesSnapshot && !usedSnapshot)
                {
                    refresh = true; // show the screen as it is now, not as it was when the page opened
                }
            }

            if (refresh)
            {
                RefreshSnapshot();
            }
        }
        catch (Exception ex)
        {
            Log.Error("The cover preview could not follow a settings change.", ex);
        }
    }

    /// <summary>Takes a screenshot of the monitor the cover would appear on and gives it to the cover.</summary>
    private async void RefreshSnapshot()
    {
        if (_capturing || !_attached || _services is null)
        {
            return;
        }

        _capturing = true;
        try
        {
            AppServices services = _services;
            bool modeOne = services.Engine.Mode == CurtainMode.FullCurtain;

            MonitorInfo? monitor = modeOne
                ? services.Monitors.GetCoveredMonitors(services.Settings.Current.Monitors).FirstOrDefault()
                : services.Monitors.GetMirrorMonitor(services.Settings.Current.Monitors);
            if (monitor is null)
            {
                return;
            }

            // The preview gets the shape of that monitor.
            double aspect = monitor.Width > 0 && monitor.Height > 0 ? (double)monitor.Width / monitor.Height : 16.0 / 9.0;
            Cover.Height = 1080;
            Cover.Width = Math.Round(1080 * Math.Clamp(aspect, 0.4, 4.0));

            if (modeOne && services.Engine.IsCurtainOn)
            {
                // The full curtain is down: a screenshot now would only show the curtain.
                // Use the picture the curtain itself took, if there is one.
                BitmapSource? fromCurtain = ViewerFeed.Get(services).CurtainSnapshot;
                if (fromCurtain is not null)
                {
                    Cover.Snapshot = fromCurtain;
                }
                return;
            }

            BitmapSource? picture = await Task.Run(() => ScreenGrabber.Capture(monitor, ScreenshotWidth));
            if (picture is not null && _attached)
            {
                Cover.Snapshot = picture;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Refreshing the cover preview failed.", ex);
        }
        finally
        {
            _capturing = false;
        }
    }
}
