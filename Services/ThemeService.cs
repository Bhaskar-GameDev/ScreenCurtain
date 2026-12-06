using System;
using System.Collections.ObjectModel;
using System.Windows;
using ScreenCurtain.Models;

namespace ScreenCurtain.Services;

/// <summary>
/// Switches the dashboard between the dark and the light look while the app is running.
/// All colors live in Themes/Dark.xaml and Themes/Light.xaml; this class swaps one for the other.
/// </summary>
public sealed class ThemeService : IStartable
{
    private readonly AppServices _services;

    // App.xaml loads Dark.xaml, so that is what is on screen until something else is applied.
    private AppTheme _applied = AppTheme.Dark;

    public ThemeService(AppServices services)
    {
        _services = services;
    }

    /// <summary>The theme currently on screen.</summary>
    public static AppTheme CurrentTheme { get; private set; } = AppTheme.Dark;

    /// <summary>True while the dark theme is on screen (the dashboard uses this for its title bar).</summary>
    public static bool IsDark => CurrentTheme == AppTheme.Dark;

    /// <summary>Raised after the theme was swapped. Windows use it to recolor their title bar.</summary>
    public static event EventHandler? ThemeChanged;

    public void Start()
    {
        Apply();
        _services.Settings.Changed += OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(SettingsSection.General))
        {
            Apply();
        }
    }

    private void Apply()
    {
        try
        {
            AppTheme wanted = _services.Settings.Current.General.Theme;
            if (wanted == _applied)
            {
                return;
            }

            Application? app = Application.Current;
            if (app is null)
            {
                return;
            }

            string file = wanted == AppTheme.Light ? "Light.xaml" : "Dark.xaml";
            var dictionary = new ResourceDictionary
            {
                Source = new Uri("/ScreenCurtain;component/Themes/" + file, UriKind.Relative)
            };

            // Position 0 is reserved for the theme (see App.xaml). Replacing it makes every
            // {DynamicResource Brush.Xxx} in the app pick up the new colors at once.
            Collection<ResourceDictionary> merged = app.Resources.MergedDictionaries;
            if (merged.Count > 0)
            {
                merged[0] = dictionary;
            }
            else
            {
                merged.Add(dictionary);
            }

            _applied = wanted;
            CurrentTheme = wanted;
            Log.Info($"Theme: {wanted}.");
        }
        catch (Exception ex)
        {
            // The app stays usable in the theme it already has.
            Log.Error("Could not switch the theme.", ex);
            return;
        }

        RaiseThemeChanged();
    }

    private static void RaiseThemeChanged()
    {
        EventHandler? handlers = ThemeChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(null, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Error("A theme listener failed.", ex);
            }
        }
    }
}
