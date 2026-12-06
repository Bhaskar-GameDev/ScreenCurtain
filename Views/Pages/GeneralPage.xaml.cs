using System;
using System.Windows;
using System.Windows.Controls;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain.Views.Pages;

/// <summary>
/// The General page of the dashboard. Everything it shows comes from its view model
/// (GeneralPageViewModel); this file only asks "are you sure?" before a reset.
/// </summary>
public partial class GeneralPage : UserControl
{
    public GeneralPage()
    {
        InitializeComponent();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is not GeneralPageViewModel viewModel)
            {
                return;
            }

            const string question =
                "This puts every setting back to how it was when ScreenCurtain was first started: " +
                "cover, hotkeys, auto rules, masks and all the rest.\n\n" +
                "Saved profiles are not deleted.\n\n" +
                "Reset everything now?";

            Window? owner = Window.GetWindow(this);
            MessageBoxResult answer = owner is null
                ? MessageBox.Show(question, "Reset ScreenCurtain", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                : MessageBox.Show(owner, question, "Reset ScreenCurtain", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer == MessageBoxResult.Yes)
            {
                viewModel.ResetEverything();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not reset the settings.", ex);
        }
    }
}
