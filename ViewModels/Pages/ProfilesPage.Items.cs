using System.Windows.Input;

namespace ScreenCurtain.ViewModels.Pages;

/// <summary>One saved profile in the list of the Profiles page.</summary>
public sealed class ProfileItemViewModel : ObservableObject
{
    private bool _isActive;

    public ProfileItemViewModel(ProfilesPageViewModel owner, string name)
    {
        Name = name;
        UseCommand = new RelayCommand(() => owner.Use(Name));
        UpdateCommand = new RelayCommand(() => owner.UpdateFromCurrent(Name));
    }

    public string Name { get; }

    /// <summary>True for the profile that was applied or saved last (it gets an "Active" mark).</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>Makes this profile the current configuration.</summary>
    public ICommand UseCommand { get; }

    /// <summary>Overwrites this profile with the current configuration.</summary>
    public ICommand UpdateCommand { get; }
}
