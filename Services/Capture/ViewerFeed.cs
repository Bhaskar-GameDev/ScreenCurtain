using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services.Capture;

/// <summary>
/// A small notice board shared by the parts that draw covers, so the dashboard preview can show
/// exactly what viewers get: the Share Window publishes its picture here, and the Mode 1 curtain
/// publishes the screenshot it uses for Blur and Freeze.
/// Get it with <see cref="Get"/>. UI thread only.
/// </summary>
public sealed class ViewerFeed
{
    private Visual? _shareWindowContent;
    private BitmapSource? _curtainSnapshot;
    private MonitorInfo? _curtainMonitor;

    public static ViewerFeed Get(AppServices services) => services.GetOrCreate(() => new ViewerFeed());

    /// <summary>Raised after any of the values changed.</summary>
    public event EventHandler? Changed;

    /// <summary>What the open Share Window shows (the element that fills it), or null while it is closed.</summary>
    public Visual? ShareWindowContent
    {
        get => _shareWindowContent;
        set
        {
            if (!ReferenceEquals(_shareWindowContent, value))
            {
                _shareWindowContent = value;
                Raise();
            }
        }
    }

    /// <summary>The first monitor the Mode 1 curtain currently covers, or null while the curtain is up.</summary>
    public MonitorInfo? CurtainMonitor => _curtainMonitor;

    /// <summary>The screenshot the curtain on <see cref="CurtainMonitor"/> uses for Blur / Freeze, or null.</summary>
    public BitmapSource? CurtainSnapshot => _curtainSnapshot;

    public void SetCurtain(MonitorInfo? monitor, BitmapSource? snapshot)
    {
        if (Equals(_curtainMonitor, monitor) && ReferenceEquals(_curtainSnapshot, snapshot))
        {
            return;
        }

        _curtainMonitor = monitor;
        _curtainSnapshot = snapshot;
        Raise();
    }

    private void Raise()
    {
        EventHandler? handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Error("A preview listener failed.", ex);
            }
        }
    }
}
