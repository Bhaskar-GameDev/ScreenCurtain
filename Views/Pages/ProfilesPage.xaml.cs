using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain.Views.Pages;

/// <summary>
/// The "Profiles" page of the dashboard. The logic is in ProfilesPageViewModel; this file only
/// opens the file pickers and asks "are you sure?" before a profile is deleted.
/// </summary>
public partial class ProfilesPage : UserControl
{
    private const string FileFilter = "ScreenCurtain profile (*.json)|*.json|All files (*.*)|*.*";

    public ProfilesPage()
    {
        InitializeComponent();
    }

    private ProfilesPageViewModel? ViewModel => DataContext as ProfilesPageViewModel;

    /// <summary>The profile whose row contains the clicked button.</summary>
    private static ProfileItemViewModel? ProfileOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as ProfileItemViewModel;

    private void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ProfilesPageViewModel? viewModel = ViewModel;
            ProfileItemViewModel? profile = ProfileOf(sender);
            if (viewModel is null || profile is null)
            {
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "Export profile",
                Filter = FileFilter,
                DefaultExt = ".json",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = SafeFileName(profile.Name) + ".json"
            };

            Window? owner = Window.GetWindow(this);
            bool? chosen = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (chosen == true && !string.IsNullOrWhiteSpace(dialog.FileName))
            {
                viewModel.ExportTo(profile.Name, dialog.FileName);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: the export dialog failed.", ex);
        }
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ProfilesPageViewModel? viewModel = ViewModel;
            if (viewModel is null)
            {
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = "Import profile",
                Filter = FileFilter,
                CheckFileExists = true
            };

            Window? owner = Window.GetWindow(this);
            bool? chosen = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (chosen == true && !string.IsNullOrWhiteSpace(dialog.FileName))
            {
                viewModel.ImportFrom(dialog.FileName);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: the import dialog failed.", ex);
        }
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ProfilesPageViewModel? viewModel = ViewModel;
            ProfileItemViewModel? profile = ProfileOf(sender);
            if (viewModel is null || profile is null)
            {
                return;
            }

            string question = $"Delete the profile \"{profile.Name}\"?\n\nYour current settings stay as they are.";
            Window? owner = Window.GetWindow(this);
            MessageBoxResult answer = owner is null
                ? MessageBox.Show(question, "ScreenCurtain", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                : MessageBox.Show(owner, question, "ScreenCurtain", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

            if (answer == MessageBoxResult.Yes)
            {
                viewModel.Delete(profile.Name);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profiles page: deleting the profile failed.", ex);
        }
    }

    /// <summary>A profile name with any character replaced that Windows does not allow in file names.</summary>
    private static string SafeFileName(string name)
    {
        string result = name;
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            result = result.Replace(invalid, '_');
        }

        return string.IsNullOrWhiteSpace(result) ? "profile" : result;
    }
}
