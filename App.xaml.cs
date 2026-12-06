using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain;

/// <summary>
/// Starts the app: creates every part, connects them through <see cref="AppServices"/>,
/// starts them, and shuts everything down cleanly at exit.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceName = @"Local\ScreenCurtain.SingleInstance";
    private const string ShowDashboardName = @"Local\ScreenCurtain.ShowDashboard";

    /// <summary>Every service of the running app. Controls created from XAML use this to reach them.</summary>
    public static AppServices Services { get; private set; } = new AppServices();

    /// <summary>
    /// True once the app is really shutting down. Windows that normally refuse to close
    /// (the curtain, the masks, the Share Window, the dashboard) let the close through then.
    /// </summary>
    public static bool IsExiting { get; private set; }

    /// <summary>Every part in the order it was created (started in this order, disposed in reverse).</summary>
    private readonly List<object> _parts = new();

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showDashboardSignal;
    private RegisteredWaitHandle? _showDashboardWait;
    private SettingsStore? _settingsStore;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The app lives in the tray; it only ends when Exit is chosen.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Only one copy may run (two would fight over the hotkeys). Starting it again opens the dashboard.
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceName, out _ownsMutex);
        if (!_ownsMutex)
        {
            SignalRunningCopy();
            Shutdown();
            return;
        }

        // Safety net: log unexpected errors instead of crashing.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Fatal error.", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Background task error.", args.Exception);
            args.SetObserved();
        };

        try
        {
            System.Windows.Forms.Application.EnableVisualStyles(); // modern look for the tray menu

            CreateParts();
            StartParts();
            ListenForSecondCopy();

            if (_settingsStore?.LoadWarning is string warning)
            {
                Services.Notifier.Notify("Settings problem", warning, isWarning: true);
            }

            Log.Info("ScreenCurtain started.");
        }
        catch (Exception ex)
        {
            Log.Error("ScreenCurtain could not start.", ex);
            MessageBox.Show(
                "ScreenCurtain could not start.\n\n" + ex.Message + "\n\nDetails were written to:\n" + Log.FilePath,
                "ScreenCurtain", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>
    /// Step 1: construct everything. Constructors only store references, so the order here
    /// just has to put each service into AppServices; nothing is used yet.
    /// </summary>
    private void CreateParts()
    {
        var s = new AppServices();
        Services = s;
        s.RequestExit = () =>
        {
            // Mark the shutdown BEFORE it starts: WPF closes every window first, and the
            // windows that otherwise only hide themselves must really close now.
            IsExiting = true;
            Shutdown();
        };

        _settingsStore = new SettingsStore();
        s.Settings = _settingsStore;

        s.Monitors = Add(new MonitorService());
        s.Hotkeys = Add(new HotkeyService());
        s.Engine = Add(new CurtainEngine(s));
        s.Activity = Add(new ActivityLog(s));
        s.Notifier = Add(new TrayService(s));
        Add(new ThemeService(s));
        s.Mic = Add(new MicService(s));
        s.Capture = Add(new ScreenCaptureService(s));
        Add(new CurtainService(s));
        s.ShareWindow = Add(new ShareWindowService(s));
        Add(new Mode2BadgeService(s));
        Add(new MaskOverlayService(s));
        s.Desktop = Add(new DesktopService(s));
        s.Startup = Add(new StartupService(s));
        s.Silencer = Add(new NotificationSilencer(s));
        s.Profiles = Add(new ProfileService(s));
        s.Input = Add(new InputBindingService(s));
        s.AutoRules = Add(new AutoRuleService(s));
        Add(new IdleService(s));
        Add(new ShareReminderService(s));

        // The dashboard pages, in sidebar order.
        var pages = new List<PageViewModel>
        {
            new HomePageViewModel(s),
            new CoverPageViewModel(s),
            new AutoRulesPageViewModel(s),
            new MasksPageViewModel(s),
            new HotkeysPageViewModel(s),
            new MonitorsPageViewModel(s),
            new AudioPageViewModel(s),
            new ProfilesPageViewModel(s),
            new ActivityLogPageViewModel(s),
            new GeneralPageViewModel(s)
        };

        s.Dashboard = Add(new DashboardService(s, pages));
    }

    private T Add<T>(T part) where T : class
    {
        _parts.Add(part);
        return part;
    }

    /// <summary>Step 2: let every part connect to the others. One failing feature must not stop the rest.</summary>
    private void StartParts()
    {
        foreach (object part in _parts)
        {
            if (part is not IStartable startable)
            {
                continue;
            }

            try
            {
                startable.Start();
            }
            catch (Exception ex)
            {
                Log.Error($"{part.GetType().Name} could not start; that feature is unavailable this session.", ex);
            }
        }
    }

    // ------------------------------------------------------------------ single instance

    /// <summary>A second copy was started: ask the running copy to show its dashboard.</summary>
    private static void SignalRunningCopy()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowDashboardName, out EventWaitHandle? signal))
            {
                signal.Set();
                signal.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not signal the running copy.", ex);
        }
    }

    private void ListenForSecondCopy()
    {
        try
        {
            _showDashboardSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowDashboardName);
            _showDashboardWait = ThreadPool.RegisterWaitForSingleObject(
                _showDashboardSignal,
                (_, _) => Dispatcher.BeginInvoke(new Action(ShowDashboardSafely)),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            Log.Error("Could not set up the 'show dashboard' signal (not serious).", ex);
        }
    }

    private static void ShowDashboardSafely()
    {
        try
        {
            Services.Dashboard.Show();
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the dashboard.", ex);
        }
    }

    // ------------------------------------------------------------------ errors and exit

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unexpected error (the app keeps running).", e.Exception);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true; // also for an exit that did not go through RequestExit

        try
        {
            _showDashboardWait?.Unregister(null);
            _showDashboardSignal?.Dispose();
            _settingsStore?.SaveNow();
        }
        catch (Exception ex)
        {
            Log.Error("Clean-up step failed.", ex);
        }

        // Reverse order: the things that depend on others go first.
        for (int i = _parts.Count - 1; i >= 0; i--)
        {
            if (_parts[i] is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error($"Clean-up of {_parts[i].GetType().Name} failed.", ex);
                }
            }
        }

        if (_singleInstanceMutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch (Exception ex)
                {
                    Log.Error("Could not release the single-instance lock.", ex);
                }
            }

            _singleInstanceMutex.Dispose();
        }

        Log.Info("ScreenCurtain exited.");
        base.OnExit(e);
    }
}
