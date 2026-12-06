using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenCurtain.Models;
using ScreenCurtain.Services;
using ScreenCurtain.Services.Capture;

namespace ScreenCurtain.Controls;

/// <summary>
/// A small live picture of exactly what viewers currently get (Home page).
/// Mode 2: a live copy of the Share Window's picture. Mode 1 with the curtain on: the cover.
/// Mode 1 with the curtain off: a screenshot of the first covered monitor, refreshed about
/// once per second. It only works while it is on screen, and stops everything when it is not.
/// </summary>
public partial class ViewerPreview : UserControl
{
    /// <summary>Screenshots for the preview are shrunk to this width: plenty for a small picture.</summary>
    private const int ScreenshotWidth = 960;

    private const double StageWidth = 1920;
    private const double StageHeight = 1080;

    private readonly DispatcherTimer _timer;
    private AppServices? _services;
    private ViewerFeed? _feed;
    private bool _attached;
    private bool _capturing;

    public ViewerPreview()
    {
        InitializeComponent();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => RefreshScreenshot();

        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) => UpdateState();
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
            ViewerFeed feed = ViewerFeed.Get(services);

            services.Engine.StateChanged += OnSomethingChanged;
            feed.Changed += OnSomethingChanged;

            _services = services;
            _feed = feed;
            _attached = true;
        }
        catch (Exception ex)
        {
            // For example in a design tool, where the app's services do not exist.
            Log.Error("The viewer preview could not start.", ex);
            return;
        }

        UpdateState();
    }

    private void Detach()
    {
        _timer.Stop();

        if (!_attached)
        {
            return;
        }

        _attached = false;

        try
        {
            if (_services is not null)
            {
                _services.Engine.StateChanged -= OnSomethingChanged;
            }
            if (_feed is not null)
            {
                _feed.Changed -= OnSomethingChanged;
            }

            // Let go of pictures and of the link to the Share Window.
            ShareMirror.Fill = null;
            ScreenImage.Source = null;
            Cover.Snapshot = null;
        }
        catch (Exception ex)
        {
            Log.Error("The viewer preview could not stop cleanly.", ex);
        }
    }

    private void OnSomethingChanged(object? sender, EventArgs e) => UpdateState();

    /// <summary>Picks the layer that matches what viewers get right now.</summary>
    private void UpdateState()
    {
        if (!_attached || _services is null || _feed is null)
        {
            return;
        }

        try
        {
            CurtainMode mode = _services.Engine.Mode;
            bool curtainOn = _services.Engine.IsCurtainOn;
            Visual? shareContent = _feed.ShareWindowContent;

            if (mode == CurtainMode.ViewerOnly && shareContent is not null)
            {
                // Mode 2: paint a live copy of the Share Window's content (cover, masks and all).
                _timer.Stop();
                if (ShareMirror.Fill is not VisualBrush current || !ReferenceEquals(current.Visual, shareContent))
                {
                    ShareMirror.Fill = new VisualBrush(shareContent)
                    {
                        Stretch = Stretch.Uniform,
                        AlignmentX = AlignmentX.Center,
                        AlignmentY = AlignmentY.Center
                    };
                }

                ShareMirror.Visibility = Visibility.Visible;
                Cover.Visibility = Visibility.Collapsed;
                ScreenImage.Visibility = Visibility.Collapsed;
                Cover.Snapshot = null;
                return;
            }

            ShareMirror.Visibility = Visibility.Collapsed;
            ShareMirror.Fill = null;

            if (mode == CurtainMode.FullCurtain && curtainOn)
            {
                // Mode 1, curtain on: the same cover (and the same screenshot) as the real curtain.
                _timer.Stop();
                FitCoverTo(_feed.CurtainMonitor);
                Cover.Snapshot = _feed.CurtainSnapshot;
                Cover.Visibility = Visibility.Visible;
                ScreenImage.Visibility = Visibility.Collapsed;
                return;
            }

            // Curtain off: viewers see the real screen.
            Cover.Visibility = Visibility.Collapsed;
            Cover.Snapshot = null;
            ScreenImage.Visibility = Visibility.Visible;

            if (IsVisible)
            {
                if (!_timer.IsEnabled)
                {
                    _timer.Start();
                    RefreshScreenshot();
                }
            }
            else
            {
                _timer.Stop();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Updating the viewer preview failed.", ex);
        }
    }

    /// <summary>Gives the cover the shape of the monitor it stands for, inside the 16:9 stage.</summary>
    private void FitCoverTo(MonitorInfo? monitor)
    {
        double aspect = monitor is not null && monitor.Width > 0 && monitor.Height > 0
            ? (double)monitor.Width / monitor.Height
            : StageWidth / StageHeight;

        if (aspect >= StageWidth / StageHeight)
        {
            Cover.Width = StageWidth;
            Cover.Height = Math.Max(1.0, StageWidth / aspect);
        }
        else
        {
            Cover.Height = StageHeight;
            Cover.Width = Math.Max(1.0, StageHeight * aspect);
        }
    }

    /// <summary>Takes a new screenshot in the background and shows it (skipped while the last one is still in the making).</summary>
    private async void RefreshScreenshot()
    {
        if (_capturing || !_attached || _services is null || !IsVisible)
        {
            return;
        }

        _capturing = true;
        try
        {
            AppServices services = _services;
            MonitorInfo? monitor = services.Engine.Mode == CurtainMode.ViewerOnly
                ? services.Monitors.GetMirrorMonitor(services.Settings.Current.Monitors)
                : services.Monitors.GetCoveredMonitors(services.Settings.Current.Monitors).FirstOrDefault();
            if (monitor is null)
            {
                return;
            }

            BitmapSource? picture = await Task.Run(() => ScreenGrabber.Capture(monitor, ScreenshotWidth));

            // Things may have changed while the screenshot was taken (for example the curtain dropped).
            if (picture is not null && _attached && ScreenImage.Visibility == Visibility.Visible &&
                !(services.Engine.IsCurtainOn && services.Engine.Mode == CurtainMode.FullCurtain))
            {
                ScreenImage.Source = picture;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Refreshing the viewer preview failed.", ex);
        }
        finally
        {
            _capturing = false;
        }
    }
}
