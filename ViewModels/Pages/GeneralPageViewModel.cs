using System;
using System.Diagnostics;
using System.IO;
using ScreenCurtain.Models;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The General page: start with Windows, start minimized, dark or light theme,
/// reset to defaults, exit, and a few facts about the app.
/// </summary>
public sealed class GeneralPageViewModel : PageViewModel
{
    private string _message = "";

    public GeneralPageViewModel(AppServices services)
        : base(services, "General", "")
    {
        OpenSettingsFolderCommand = new RelayCommand(OpenSettingsFolder);
        ExitCommand = new RelayCommand(Exit);
    }

    // ------------------------------------------------------------------ start-up

    public bool StartWithWindows
    {
        get => Settings.General.StartWithWindows;
        set
        {
            if (Settings.General.StartWithWindows == value)
            {
                return;
            }

            // The start-up service hears this change and tells Windows.
            Settings.General.StartWithWindows = value;
            Commit(SettingsSection.General);
            OnPropertyChanged(nameof(StartupWarning));
        }
    }

    /// <summary>Shown when Windows does not agree with the switch above ("" when all is well).</summary>
    public string StartupWarning
    {
        get
        {
            bool wanted = Settings.General.StartWithWindows;
            bool? real = PageGuard.Read<bool?>(() => Services.Startup.IsEnabled(), null, "the start-up state");

            if (real is null || real.Value == wanted)
            {
                return "";
            }

            return wanted
                ? "ScreenCurtain could not add itself to the Windows start-up list. Switch this off and on again to retry."
                : "ScreenCurtain is still on the Windows start-up list. Switch this on and off again to retry.";
        }
    }

    public bool StartMinimized
    {
        get => Settings.General.StartMinimized;
        set
        {
            if (Settings.General.StartMinimized == value)
            {
                return;
            }

            Settings.General.StartMinimized = value;
            Commit(SettingsSection.General);
        }
    }

    // ------------------------------------------------------------------ theme

    public AppTheme Theme
    {
        get => Settings.General.Theme;
        set
        {
            if (Settings.General.Theme == value)
            {
                return;
            }

            Settings.General.Theme = value;
            Commit(SettingsSection.General);
        }
    }

    // ------------------------------------------------------------------ buttons

    public RelayCommand OpenSettingsFolderCommand { get; }

    public RelayCommand ExitCommand { get; }

    /// <summary>Result of the last button press when there is something to tell ("" otherwise).</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    private void OpenSettingsFolder()
    {
        try
        {
            string folder = Services.Settings.FolderPath;
            Directory.CreateDirectory(folder);

            // UseShellExecute lets Windows open the folder in File Explorer.
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            Message = "";
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the settings folder.", ex);
            Message = "The settings folder could not be opened. Its location is shown under About below.";
        }
    }

    /// <summary>
    /// Puts every setting back to its default (the page asks "are you sure?" first).
    /// The color theme is kept so the window does not suddenly change its look.
    /// </summary>
    public void ResetEverything()
    {
        try
        {
            var fresh = new AppSettings();
            fresh.General.Theme = Settings.General.Theme;

            // No source given on purpose: every page, this one included, refreshes itself.
            Services.Settings.Replace(fresh);
            Message = "All settings are back to their defaults.";
        }
        catch (Exception ex)
        {
            Log.Error("Could not reset the settings.", ex);
            Message = "The settings could not be reset.";
        }
    }

    private void Exit()
    {
        PageGuard.Run(() => Services.RequestExit(), "exit the app");
    }

    // ------------------------------------------------------------------ about

    public string VersionText
    {
        get
        {
            try
            {
                Version? version = typeof(GeneralPageViewModel).Assembly.GetName().Version;
                return version is null ? "ScreenCurtain" : "ScreenCurtain version " + version.ToString(3);
            }
            catch (Exception)
            {
                return "ScreenCurtain";
            }
        }
    }

    /// <summary>The folder that holds settings.json.</summary>
    public string SettingsFolder => PageGuard.Read(() => Services.Settings.FolderPath, Log.FolderPath, "the settings folder");

    public string LogFile => Log.FilePath;

    // ------------------------------------------------------------------ refreshing

    protected override void OnActivated()
    {
        Message = "";
        OnPropertyChanged(string.Empty);
    }
}
