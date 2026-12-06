using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using ScreenCurtain.Services;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>
/// The "Profiles" page: save the whole configuration under a name, switch between saved
/// profiles with one click, and move them to another computer as a file.
/// The file pickers and the "are you sure?" question are opened by the view, which then
/// calls ExportTo, ImportFrom and Delete here.
/// </summary>
public sealed class ProfilesPageViewModel : PageViewModel
{
    private string _newProfileName = "";
    private string _statusText = "";
    private string _errorText = "";
    private bool _listening;

    public ProfilesPageViewModel(AppServices services)
        : base(services, "Profiles", "")
    {
        Profiles = new ObservableCollection<ProfileItemViewModel>();
        SaveAsCommand = new RelayCommand(SaveAs);
    }

    // ------------------------------------------------------------------ what the page shows

    public ObservableCollection<ProfileItemViewModel> Profiles { get; }

    public bool HasNoProfiles => Profiles.Count == 0;

    /// <summary>Name of the profile in use, or a sentence saying there is none.</summary>
    public string ActiveProfileText
    {
        get
        {
            string active = Settings.General.ActiveProfile ?? "";
            return active.Length == 0 ? "Active profile: none" : $"Active profile: {active}";
        }
    }

    /// <summary>Text typed into the "new profile name" box.</summary>
    public string NewProfileName
    {
        get => _newProfileName;
        set => SetProperty(ref _newProfileName, value ?? "");
    }

    /// <summary>Short "it worked" line (shown in green). Empty = hidden.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>What went wrong (shown in the warning color). Empty = hidden.</summary>
    public string ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    public ICommand SaveAsCommand { get; }

    // ------------------------------------------------------------------ page life cycle

    protected override void OnActivated()
    {
        ShowSuccess("");
        StartListening();
        RefreshProfiles();
        OnPropertyChanged(string.Empty);
    }

    protected override void OnDeactivated()
    {
        StopListening();
    }

    protected override void OnSettingsChangedElsewhere(SettingsSection section)
    {
        // Applying a profile replaces all settings: update the "Active" marks.
        RefreshActiveMarks();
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
            Services.Profiles.ProfilesChanged += OnProfilesChanged;
            _listening = true;
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: could not start watching the profile list.", ex);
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
            Services.Profiles.ProfilesChanged -= OnProfilesChanged;
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: could not stop watching the profile list.", ex);
        }
    }

    private void OnProfilesChanged(object? sender, EventArgs e) => RefreshProfiles();

    /// <summary>Reads the saved profiles again. The list is only rebuilt when the names really changed.</summary>
    private void RefreshProfiles()
    {
        List<string> names;
        try
        {
            names = Services.Profiles.GetNames()
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: could not list the profiles.", ex);
            names = new List<string>();
        }

        if (!Profiles.Select(p => p.Name).SequenceEqual(names, StringComparer.Ordinal))
        {
            Profiles.Clear();
            foreach (string name in names)
            {
                Profiles.Add(new ProfileItemViewModel(this, name));
            }
        }

        RefreshActiveMarks();
        OnPropertyChanged(nameof(HasNoProfiles));
    }

    private void RefreshActiveMarks()
    {
        string active = Settings.General.ActiveProfile ?? "";
        foreach (ProfileItemViewModel item in Profiles)
        {
            item.IsActive = active.Length > 0 && string.Equals(item.Name, active, StringComparison.OrdinalIgnoreCase);
        }

        OnPropertyChanged(nameof(ActiveProfileText));
    }

    private void ShowSuccess(string text)
    {
        ErrorText = "";
        StatusText = text;
    }

    private void ShowError(string? error, string fallback)
    {
        StatusText = "";
        ErrorText = string.IsNullOrWhiteSpace(error) ? fallback : error;
    }

    // ------------------------------------------------------------------ actions

    /// <summary>"Save as profile": stores the current configuration under the typed name.</summary>
    private void SaveAs()
    {
        string name = (NewProfileName ?? "").Trim();
        if (name.Length == 0)
        {
            ShowError(null, "Type a name for the profile first.");
            return;
        }

        // Saving under an existing name would silently overwrite it; that is what "Update" is for.
        if (Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ShowError(null, $"A profile named \"{name}\" already exists. Use its \"Update from current settings\" button to overwrite it, or type another name.");
            return;
        }

        try
        {
            if (Services.Profiles.Save(name, out string? error))
            {
                NewProfileName = "";
                ShowSuccess($"Saved the current settings as \"{name}\".");
            }
            else
            {
                ShowError(error, "The profile could not be saved.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: saving the profile failed.", ex);
            ShowError(null, "The profile could not be saved.");
        }

        RefreshProfiles();
    }

    /// <summary>"Use": makes a saved profile the current configuration.</summary>
    internal void Use(string name)
    {
        try
        {
            if (Services.Profiles.Apply(name, out string? error))
            {
                ShowSuccess($"Now using \"{name}\".");
            }
            else
            {
                ShowError(error, "The profile could not be applied.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: applying the profile failed.", ex);
            ShowError(null, "The profile could not be applied.");
        }

        RefreshProfiles();
    }

    /// <summary>"Update from current settings": overwrites a saved profile with the current configuration.</summary>
    internal void UpdateFromCurrent(string name)
    {
        try
        {
            if (Services.Profiles.Save(name, out string? error))
            {
                ShowSuccess($"\"{name}\" now holds the current settings.");
            }
            else
            {
                ShowError(error, "The profile could not be updated.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: updating the profile failed.", ex);
            ShowError(null, "The profile could not be updated.");
        }

        RefreshProfiles();
    }

    /// <summary>Deletes a saved profile (the view has already asked "are you sure?").</summary>
    public void Delete(string name)
    {
        try
        {
            if (Services.Profiles.Delete(name, out string? error))
            {
                ShowSuccess($"Deleted \"{name}\".");
            }
            else
            {
                ShowError(error, "The profile could not be deleted.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: deleting the profile failed.", ex);
            ShowError(null, "The profile could not be deleted.");
        }

        RefreshProfiles();
    }

    /// <summary>Writes a saved profile to a file the user picked.</summary>
    public void ExportTo(string name, string filePath)
    {
        try
        {
            if (Services.Profiles.Export(name, filePath, out string? error))
            {
                ShowSuccess($"Exported \"{name}\" to {filePath}");
            }
            else
            {
                ShowError(error, "The profile could not be exported.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: exporting the profile failed.", ex);
            ShowError(null, "The profile could not be exported.");
        }
    }

    /// <summary>Adds a profile from a file the user picked.</summary>
    public void ImportFrom(string filePath)
    {
        try
        {
            if (Services.Profiles.Import(filePath, out string? name, out string? error))
            {
                ShowSuccess(string.IsNullOrWhiteSpace(name)
                    ? "The profile was imported."
                    : $"Imported the profile \"{name}\". Press \"Use\" to switch to it.");
            }
            else
            {
                ShowError(error, "The profile could not be imported.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: importing the profile failed.", ex);
            ShowError(null, "The profile could not be imported.");
        }

        RefreshProfiles();
    }
}
