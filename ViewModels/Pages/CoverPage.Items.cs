namespace ScreenCurtain.ViewModels.Pages;

/// <summary>One saved cover image in the list on the Cover page, with its own two buttons.</summary>
public sealed class CoverImageItem
{
    public CoverImageItem(
        int index,
        string fullPath,
        string fileName,
        bool isActive,
        bool isMissing,
        RelayCommand useCommand,
        RelayCommand removeCommand)
    {
        Index = index;
        FullPath = fullPath;
        FileName = fileName;
        IsActive = isActive;
        IsMissing = isMissing;
        UseCommand = useCommand;
        RemoveCommand = removeCommand;
    }

    /// <summary>Position in the saved list (Settings.Cover.ImagePresets).</summary>
    public int Index { get; }

    /// <summary>Whole path of the file (shown as a tooltip).</summary>
    public string FullPath { get; }

    /// <summary>Just the file name, e.g. "holiday.jpg".</summary>
    public string FileName { get; }

    /// <summary>True for the image that is shown when the cover type is Image.</summary>
    public bool IsActive { get; }

    /// <summary>The opposite of IsActive (lets the "Use this one" button switch itself off).</summary>
    public bool IsNotActive => !IsActive;

    /// <summary>True when the file no longer exists where it was saved.</summary>
    public bool IsMissing { get; }

    public RelayCommand UseCommand { get; }

    public RelayCommand RemoveCommand { get; }
}
